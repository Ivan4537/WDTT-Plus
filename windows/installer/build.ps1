param(
    [Parameter(Mandatory)][string]$PayloadDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Wix = 'wix',
    [string]$Python = 'python',
    [string]$DotNet = 'dotnet',
    [ValidatePattern('^\d{1,3}\.\d{1,3}\.\d{1,5}$')][string]$PackageVersion,
    [AllowEmptyString()][ValidatePattern('^(|development|beta\.[1-9][0-9]{0,3})$')][string]$PackageLabel
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:OS -ne 'Windows_NT') { throw 'Упаковка MSI требует Windows.' }
. (Join-Path $PSScriptRoot 'package-version.ps1')
$metadata = Get-TarvisPackageVersion
if (-not $PSBoundParameters.ContainsKey('PackageVersion')) { $PackageVersion = $metadata.Version }
if (-not $PSBoundParameters.ContainsKey('PackageLabel')) { $PackageLabel = $metadata.Label }
if ([version]$PackageVersion -gt [version]'255.255.65535') { throw 'Версия превышает ограничения MSI.' }
foreach ($Part in $PackageVersion.Split('.')) {
    if ($Part.Length -gt 1 -and $Part.StartsWith('0')) { throw 'Версия не должна содержать ведущие нули.' }
}
if ([int]$PackageVersion.Split('.')[0] -gt 255 -or [int]$PackageVersion.Split('.')[1] -gt 255 -or [int]$PackageVersion.Split('.')[2] -gt 65535) { throw 'Версия превышает ограничения MSI.' }
$Payload = (Resolve-Path -LiteralPath $PayloadDirectory).Path
$Manifest = Join-Path $Payload 'payload-manifest.json'
# Пакет разработки намеренно не объявляется подписанным выпуском.
$VersionText = (& $Wix --version | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $VersionText -notmatch '^5\.0\.2(?:\+|$)') { throw 'Для этой воспроизводимой сборки требуется WiX 5.0.2.' }
$Out = [IO.Path]::GetFullPath($OutputDirectory)
# Не размещаем собственные временные файлы через пользовательский junction.
$Ancestor = [IO.DirectoryInfo]::new([IO.Path]::GetDirectoryName($Out))
while ($Ancestor) {
    if ($Ancestor.Exists -and ($Ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Каталог результатов не должен проходить через reparse point.' }
    $Ancestor = $Ancestor.Parent
}
if ($Out.StartsWith($Payload + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or $Payload.StartsWith($Out + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or $Out -eq $Payload) { throw 'Результаты MSI должны находиться вне файлов сборки.' }
. (Join-Path $PSScriptRoot '../scripts/artifact-output.ps1')
$ArtifactOutput = New-TarvisArtifactOutput $Out 'msi-x64'
$Stage = Join-Path $ArtifactOutput.Stage 'work'
try {
    New-Item -ItemType Directory -Path $Stage | Out-Null
    & $Python -X utf8 (Join-Path $PSScriptRoot 'harvest.py') $Payload (Join-Path $Stage 'Payload.wxs') --manifest $Manifest
    if ($LASTEXITCODE -ne 0) { throw 'Манифест файлов сборки не прошёл проверку.' }
    $Metadata = Get-Content -LiteralPath $Manifest -Raw -Encoding UTF8 | ConvertFrom-Json
    $Desktop = if ($Metadata.desktop) { 'yes' } else { 'no' }
    $Suffix = if ($PackageLabel) { "-$PackageLabel" } else { '' }
    $Name = "TARVIS-$PackageVersion-x64$Suffix.msi"
    $Candidate = Join-Path $Stage $Name
    $DirectoryCheckProject = Join-Path $PSScriptRoot 'DirectoryCheck/Tarvis.DirectoryCheck.csproj'
    $DirectoryCheckOut = Join-Path $Stage 'directory-check'
    & $DotNet build $DirectoryCheckProject -c Release -p:Platform=x64 -p:RestoreLockedMode=true -o $DirectoryCheckOut
    if ($LASTEXITCODE -ne 0) { throw 'Не удалось собрать проверку каталога установки.' }
    $DirectoryCheck = Join-Path $DirectoryCheckOut 'Tarvis.DirectoryCheck.CA.dll'
    if (!(Test-Path -LiteralPath $DirectoryCheck -PathType Leaf)) { throw 'Отсутствует проверка каталога для MSI.' }
    & $Wix build -arch x64 -d "PayloadRoot=$Payload" -d "PackageVersion=$PackageVersion" -d "IncludeDesktop=$Desktop" -d "DirectoryCheck=$DirectoryCheck" (Join-Path $PSScriptRoot 'Tarvis.wxs') (Join-Path $Stage 'Payload.wxs') -o $Candidate
    if ($LASTEXITCODE -ne 0) { throw 'Сборка MSI не прошла проверку WiX.' }
    # Повторная проверка закрывает изменение исходных файлов во время упаковки.
    & $Python -X utf8 (Join-Path $PSScriptRoot 'harvest.py') $Payload (Join-Path $Stage 'verified.wxs') --manifest $Manifest
    if ($LASTEXITCODE -ne 0) { throw 'Состав файлов изменился во время упаковки.' }
    $Hash = (Get-FileHash -LiteralPath $Candidate -Algorithm SHA256).Hash.ToLowerInvariant()
    $Result = Join-Path $ArtifactOutput.Stage $Name
    Move-Item -LiteralPath $Candidate -Destination $Result
    $Hash | Set-Content -LiteralPath ($Result + '.sha256') -Encoding ascii
    Copy-Item -LiteralPath $Manifest -Destination (Join-Path $ArtifactOutput.Stage 'payload-manifest.json')
    Remove-Item -LiteralPath $Stage -Recurse -Force
    Complete-TarvisArtifactOutput $ArtifactOutput
    Write-Host "Создан неподписанный MSI: $(Join-Path $Out $Name)"
} finally {
    # Только промежуточные файлы нового каталога, созданного этим вызовом.
    Close-TarvisArtifactOutput $ArtifactOutput
}
