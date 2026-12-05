#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PayloadDirectory,
    [Parameter(Mandatory)][ValidateSet('authenticode','unsigned-beta','unsigned-stable')][string]$ReleaseMode,
    [ValidatePattern('^[a-fA-F0-9]{40}$')][string]$PublisherThumbprint,
    [ValidatePattern('^[a-fA-F0-9]{64}$')][string]$UpdatePublisherSha256 = '',
    [uri]$TimestampUrl,
    [string]$SignTool,
    [ValidateSet('CurrentUser','LocalMachine')][string]$CertificateStore = 'CurrentUser',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/release-candidate'),
    [string]$Wix = 'wix', [string]$Python = 'python', [string]$Dotnet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows) { throw 'Подготовка кандидата требует Windows и PowerShell 7.' }
if ($ReleaseMode -eq 'authenticode' -and (-not $TimestampUrl -or $TimestampUrl.Scheme -ne 'https' -or -not $TimestampUrl.Host -or $TimestampUrl.UserInfo -or $TimestampUrl.Fragment)) { throw 'Укажите HTTPS-адрес службы RFC 3161 без учётных данных.' }
. (Join-Path $PSScriptRoot 'artifact-output.ps1')
. (Join-Path $PSScriptRoot 'release-tools.ps1')
. (Join-Path $PSScriptRoot '../installer/package-version.ps1')
$releaseMetadata = Get-TarvisPackageVersion
if ($releaseMetadata.Label -eq 'development') { throw 'Подписанный выпуск должен иметь стабильную или бета-версию.' }
Assert-TarvisReleaseMode $releaseMetadata.Label $UpdatePublisherSha256 $ReleaseMode
$payload = (Resolve-Path -LiteralPath $PayloadDirectory).Path
$published = [IO.Path]::GetFullPath($OutputDirectory)
if ($published -eq $payload -or $published.StartsWith($payload + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or $payload.StartsWith($published + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Подписанный выпуск должен находиться отдельно от исходных файлов сборки.' }
Assert-TarvisArtifactOwner $payload 'payload-x64'
if ($ReleaseMode -eq 'authenticode') {
    if (-not $PublisherThumbprint -or -not $UpdatePublisherSha256 -or -not $SignTool) { throw 'Укажите сертификат, отпечаток обновлений и SignTool.' }
    $tool = Get-Command $SignTool -CommandType Application -ErrorAction Stop
    $signToolPath = $tool.Source
    $toolSignature = Get-AuthenticodeSignature -LiteralPath $signToolPath
    if ($toolSignature.Status -ne 'Valid' -or $toolSignature.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') { throw 'Нужен проверенный SignTool из Microsoft Windows SDK.' }
    $certificate = Get-Item -LiteralPath "Cert:\$CertificateStore\My\$PublisherThumbprint"
    Assert-TarvisSigningCertificate $certificate $PublisherThumbprint $UpdatePublisherSha256
} elseif ($PublisherThumbprint -or $UpdatePublisherSha256 -or $TimestampUrl -or $SignTool) { throw 'Неподписанный выпуск не принимает параметры Authenticode.' }
Initialize-TarvisAssemblyMetadataReader
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
function Invoke-ReleaseTool([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Шаг выпуска завершился ошибкой: $([IO.Path]::GetFileName($Command)) ($LASTEXITCODE)." }
}
function Assert-ReleaseApp([string]$Directory) {
    $app = Join-Path $Directory 'app/Tarvis.App.dll'
    if ([TarvisReleaseMetadata]::Read($app, 'UpdatePublisherSha256', ($ReleaseMode -in @('unsigned-beta','unsigned-stable'))) -ne $UpdatePublisherSha256) { throw 'Отпечаток издателя в готовом App не совпадает с сертификатом выпуска. Нужна сборка с UpdatePublisherSha256.' }
    foreach ($component in @('app/Tarvis.App.dll','app/Tarvis.Core.dll','cli/tarvisctl.dll','service/Tarvis.Service.dll')) {
        if ([TarvisReleaseMetadata]::Read((Join-Path $Directory $component), 'ReleaseDate') -ne $releaseMetadata.ReleaseDate) { throw 'Дата выпуска готовых компонентов расходится с метаданными.' }
    }
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $Directory 'app/Tarvis.App.exe'))
    $version = $releaseMetadata.Version + $(if ($releaseMetadata.Label) { '-' + $releaseMetadata.Label } else { '' })
    if ($info.FileVersion -ne ($releaseMetadata.Version + '.0') -or $info.ProductVersion -ne $version -or $info.ProductName -ne 'TARVIS' -or $info.CompanyName -ne 'Ivan4537') { throw 'Версия или издатель готового приложения не соответствуют метаданным текущего выпуска.' }
}
$output = New-TarvisArtifactOutput $published 'release-x64'
$payloadLock = $null
Push-Location (Join-Path $repo 'windows')
try {
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($sid in @([Security.Principal.WindowsIdentity]::GetCurrent().User.Value,'S-1-5-18','S-1-5-32-544') | Select-Object -Unique) {
        $rule = [Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid), 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
        $acl.AddAccessRule($rule)
    }
    [IO.FileSystemAclExtensions]::SetAccessControl([IO.DirectoryInfo]::new($output.Stage), $acl)
    $candidate = Join-Path $output.Stage 'work/payload'
    New-Item -ItemType Directory -Path $candidate | Out-Null
    # Исходный результат не подписывается и не меняется. Общая блокировка
    # запрещает build.ps1 ротировать его во время согласованного копирования.
    $payloadLock = [IO.File]::Open($payload + '.build.lock', [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None)
    $buildSourceText = Get-Content -LiteralPath (Join-Path $payload 'build-source.json') -Raw -Encoding UTF8
    $buildSource = $buildSourceText | ConvertFrom-Json
    if ($buildSource.format -ne 1 -or $buildSource.release_mode -ne $ReleaseMode -or $buildSource.publication_ready -ne $false -or
        $buildSource.release_date -ne $releaseMetadata.ReleaseDate -or
        $buildSource.payload_manifest_sha256 -ne (Get-FileHash (Join-Path $payload 'payload-manifest.json') -Algorithm SHA256).Hash) {
        throw 'Нужна свежая сборка из чистого снимка с -SourceManifest; обычный тестовый пакет не является кандидатом выпуска.'
    }
    $sourceManifest = Join-Path $output.Stage 'work/source.json'
    $buildSource.source | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $sourceManifest -Encoding utf8
    Invoke-ReleaseTool $Python @('-X','utf8',(Join-Path $PSScriptRoot 'source-manifest.py'),'--root',$repo,'--manifest',$sourceManifest)
    Invoke-ReleaseTool $Python @('-X','utf8',(Join-Path $repo 'windows/installer/harvest.py'),$payload,(Join-Path $output.Stage 'work/input.wxs'),'--manifest',(Join-Path $payload 'payload-manifest.json'))
    Assert-ReleaseApp $payload
    foreach ($component in @('service','cli','app')) { Copy-Item -LiteralPath (Join-Path $payload $component) -Destination $candidate -Recurse }
    Copy-Item -LiteralPath (Join-Path $payload 'payload-manifest.json') -Destination $candidate
    $payloadLock.Dispose(); $payloadLock = $null
    $steps = @{
        VerifyPayload = { param($directory)
            Invoke-ReleaseTool $Python @('-X','utf8',(Join-Path $repo 'windows/installer/harvest.py'),$directory,(Join-Path $output.Stage 'work/verified.wxs'),'--manifest',(Join-Path $directory 'payload-manifest.json'))
            Assert-ReleaseApp $directory
        }
        Sign = { param($path)
            $arguments = @(Get-TarvisSignArguments $PublisherThumbprint $TimestampUrl $CertificateStore)
            Invoke-ReleaseTool $signToolPath ($arguments + @($path))
            Invoke-ReleaseTool $signToolPath @('verify','/pa','/all','/tw',$path)
            Assert-TarvisPublisherSignature $path $PublisherThumbprint $UpdatePublisherSha256 $true
        }
        Manifest = { param($directory)
            Invoke-ReleaseTool $Python @('-X','utf8',(Join-Path $repo 'windows/installer/harvest.py'),$directory,(Join-Path $directory 'payload-manifest.json'),'--create-manifest')
        }
        Package = { param($directory,$destination)
            & (Join-Path $repo 'windows/installer/build.ps1') -PayloadDirectory $directory -OutputDirectory $destination -Wix $Wix -Python $Python | Out-Host
            $suffix = if ($releaseMetadata.Label) { '-' + $releaseMetadata.Label } else { '' }
            return Join-Path $destination "TARVIS-$($releaseMetadata.Version)-x64$suffix.msi"
        }
        Setup = { param($package,$destination)
            & (Join-Path $repo 'windows/installer/build-setup.ps1') -Package $package -Icon (Join-Path $candidate 'app/Tarvis.ico') -OutputDirectory $destination -Dotnet $Dotnet | Out-Host
            $suffix = if ($releaseMetadata.Label) { '-' + $releaseMetadata.Label } else { '' }
            return Join-Path $destination "TARVIS-$($releaseMetadata.Version)-x64$suffix-setup.exe"
        }
        Verify = { param($directory,$package,$setup)
            if ($ReleaseMode -eq 'authenticode') {
            & (Join-Path $PSScriptRoot 'verify-signatures.ps1') -ArtifactDirectory $directory -PublisherThumbprint $PublisherThumbprint -UpdatePublisherSha256 $UpdatePublisherSha256 -Package $package -SetupExe $setup -RequireTimestamp
            } else {
                foreach ($file in @((Get-TarvisOwnBinaries $directory).FullName) + @($package,$setup)) {
                    if ((Get-AuthenticodeSignature -LiteralPath $file).Status -ne 'NotSigned') { throw 'Unsigned-beta содержит неожиданную Authenticode-подпись.' }
                }
            }
            Invoke-ReleaseTool $Python @('-X','utf8',(Join-Path $repo 'windows/installer/harvest.py'),$directory,(Join-Path $output.Stage 'work/final.wxs'),'--manifest',(Join-Path $directory 'payload-manifest.json'))
        }
        Provenance = { param($destination)
            Invoke-ReleaseTool $Python @('-X','utf8',(Join-Path $PSScriptRoot 'source-manifest.py'),'--root',$repo,'--manifest',$sourceManifest)
            [IO.File]::WriteAllText((Join-Path $destination 'build-source.json'), $buildSourceText, [Text.UTF8Encoding]::new($false))
        }
    }
    Invoke-TarvisReleaseSequence $candidate $output $releaseMetadata.Version $releaseMetadata.Label $UpdatePublisherSha256 $steps $ReleaseMode $releaseMetadata.ReleaseDate
    Write-Host "Кандидат ($ReleaseMode): $published. Полный аудит публикации ещё обязателен; это не release-ready. Ничего не опубликовано."
} finally {
    if ($null -ne $payloadLock) { $payloadLock.Dispose() }
    Pop-Location
    Close-TarvisArtifactOutput $output
}
