param([ValidateSet('x64','arm64')][string]$Architecture = 'x64', [switch]$IncludeApp, [switch]$IcsComDiagnostics, [string]$WintunArchive,
    [AllowEmptyString()][ValidatePattern('^(|[A-Fa-f0-9]{64})$')][string]$UpdatePublisherSha256 = '',
    [string]$SourceManifest,
    [ValidateSet('development','authenticode','unsigned-beta','unsigned-stable')][string]$ReleaseMode = 'development')
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$Repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$Transport = Join-Path $Repo 'go_client'
$Published = Join-Path $Repo "windows/artifacts/$Architecture"
. (Join-Path $PSScriptRoot 'artifact-output.ps1')
. (Join-Path $PSScriptRoot 'release-tools.ps1')
. (Join-Path $PSScriptRoot '../installer/package-version.ps1')
function Run([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Ошибка $Command ($LASTEXITCODE)" }
}
if (-not $IsWindows) { throw 'Публикация файлов сборки и упаковка требуют Windows и PowerShell 7.' }
if ($IcsComDiagnostics -and $ReleaseMode -ne 'development') { throw 'COM-диагностика ICS предназначена только для локальной тестовой сборки.' }
$IcsDiagnosticProperty = "-p:IcsComDiagnostics=$($IcsComDiagnostics.IsPresent.ToString().ToLowerInvariant())"
if ($ReleaseMode -eq 'authenticode' -and -not $UpdatePublisherSha256) { throw 'Для Authenticode требуется отпечаток издателя.' }
if ($ReleaseMode -in @('unsigned-beta','unsigned-stable') -and $UpdatePublisherSha256) { throw 'Неподписанный выпуск не использует отпечаток Authenticode.' }
if ($ReleaseMode -ne 'development' -and -not $SourceManifest) { throw 'Для кандидата требуется чистый снимок исходников.' }
$releaseMetadata = Get-TarvisPackageVersion
if ($ReleaseMode -ne 'development') { Assert-TarvisReleaseMode $releaseMetadata.Label $UpdatePublisherSha256 $ReleaseMode }
& (Join-Path $PSScriptRoot 'test-artifact-output.ps1')
& (Join-Path $PSScriptRoot 'test-release.ps1')
if ($SourceManifest) { $SourceManifest = (Resolve-Path -LiteralPath $SourceManifest).Path }
$ArtifactOutput = New-TarvisArtifactOutput $Published "payload-$Architecture"
$Out = $ArtifactOutput.Stage
Push-Location (Join-Path $Repo 'windows') # выбирает закреплённый в репозитории global.json
try {
    if ($SourceManifest) {
        Run python @('-X','utf8','scripts/source-manifest.py','--root',$Repo,'--manifest',$SourceManifest)
    }
    $OperationAsset = Join-Path $Repo 'app/src/main/assets/server-operation'
    $PreviousOs = $env:GOOS; $PreviousArch = $env:GOARCH; $PreviousCgo = $env:CGO_ENABLED
    Push-Location $Repo
    try {
        $env:GOOS='linux'; $env:GOARCH='amd64'; $env:CGO_ENABLED='0'
        Run go @('build','-mod=readonly','-buildvcs=false','-trimpath','-ldflags=-s -w','-o',$OperationAsset,'./server-update')
    } finally { Pop-Location; $env:GOOS=$PreviousOs; $env:GOARCH=$PreviousArch; $env:CGO_ENABLED=$PreviousCgo }
    Run python @('-X','utf8','scripts/verify-contracts.py')
    Run python @('-X','utf8','-m','unittest','discover','-s','scripts','-p','test_*.py')
    Run dotnet @('restore','tests/Tarvis.Protocol.Tests/Tarvis.Protocol.Tests.csproj','--locked-mode')
    Run dotnet @('test','tests/Tarvis.Protocol.Tests/Tarvis.Protocol.Tests.csproj','-c','Release','--no-restore','--nologo')
    Run dotnet @('restore','tests/Tarvis.Core.Tests/Tarvis.Core.Tests.csproj','--locked-mode')
    Run dotnet @('test','tests/Tarvis.Core.Tests/Tarvis.Core.Tests.csproj','-c','Release','--no-restore','--nologo')
    # Тот же canonical asset, что Gradle/Android и standalone release_bundle.
    # Не создаём отдельную ветку серверного бинарника для Windows.
    $ServerAsset = Join-Path $Repo 'app/src/main/assets/server'
    $PreviousOs = $env:GOOS; $PreviousArch = $env:GOARCH; $PreviousCgo = $env:CGO_ENABLED
    Push-Location $Repo
    try {
        $env:GOOS='linux'; $env:GOARCH='amd64'; $env:CGO_ENABLED='0'
        Run go @('build','-buildvcs=false','-trimpath','-ldflags=-s -w','-o',$ServerAsset,'.')
    } finally { Pop-Location; $env:GOOS=$PreviousOs; $env:GOARCH=$PreviousArch; $env:CGO_ENABLED=$PreviousCgo }
    Push-Location $Transport
    try {
        Run go @('test','-timeout','120s','./...')
        $PreviousOs = $env:GOOS; $PreviousArch = $env:GOARCH; $PreviousCgo = $env:CGO_ENABLED
        try {
            $env:GOOS='windows'; $env:GOARCH=if ($Architecture -eq 'x64') {'amd64'} else {'arm64'}; $env:CGO_ENABLED='0'
            New-Item -ItemType Directory -Force "$Out/service" | Out-Null
            Run go @('build','-trimpath','-ldflags=-s -w','-o',"$Out/service/tarvis-client.exe",'.')
        } finally { $env:GOOS=$PreviousOs; $env:GOARCH=$PreviousArch; $env:CGO_ENABLED=$PreviousCgo }
    } finally { Pop-Location }
    Run dotnet @('publish','src/Tarvis.Service/Tarvis.Service.csproj','-c','Release','-r',"win-$Architecture",'--self-contained','true','-p:RestoreLockedMode=true',$IcsDiagnosticProperty,'-o',"$Out/service")
    & (Join-Path $PSScriptRoot 'prepare-wintun.ps1') -Architecture $Architecture -Destination "$Out/service" -Archive $WintunArchive
    Push-Location $Transport
    try {
        $WireGuardModule = & go mod download -json golang.zx2c4.com/wireguard/windows@v1.1.1 | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0) { throw 'Не удалось получить лицензию Windows-компонентов WireGuard.' }
        Copy-Item (Join-Path $WireGuardModule.Dir 'COPYING') "$Out/service/WireGuard-Windows-LICENSE.txt"
        $NetipxModule = & go mod download -json go4.org/netipx@v0.0.0-20220725152314-7e7bdc8411bf | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0) { throw 'Не удалось получить лицензию библиотеки адресных диапазонов.' }
        Copy-Item (Join-Path $NetipxModule.Dir 'LICENSE') "$Out/service/Netipx-LICENSE.txt"
    } finally { Pop-Location }
    Run dotnet @('publish','src/Tarvis.Cli/Tarvis.Cli.csproj','-c','Release','-r',"win-$Architecture",'--self-contained','true','-p:RestoreLockedMode=true',$IcsDiagnosticProperty,'-o',"$Out/cli")
    if ($IncludeApp) {
        Run dotnet @('publish','src/Tarvis.App/Tarvis.App.csproj','-c','Release','-r',"win-$Architecture",'--self-contained','true','-p:RestoreLockedMode=true',$IcsDiagnosticProperty,"-p:UpdatePublisherSha256=$UpdatePublisherSha256",'-o',"$Out/app")
        if (-not (Test-Path "$Out/app/Tarvis.App.pri")) { throw 'В пакете WinUI отсутствует Tarvis.App.pri: запуск интерфейса невозможен.' }
    }
    foreach ($Frontend in @('cli','app')) {
        if (-not (Test-Path "$Out/$Frontend")) { continue }
        New-Item -ItemType Directory -Path "$Out/$Frontend/deploy" | Out-Null
        Copy-Item -LiteralPath $ServerAsset -Destination "$Out/$Frontend/deploy/wdtt-server"
        $ServerHash = (Get-FileHash -LiteralPath $ServerAsset -Algorithm SHA256).Hash
        if ((Get-FileHash "$Out/$Frontend/deploy/wdtt-server" -Algorithm SHA256).Hash -ne $ServerHash) { throw 'Бинарник Deploy отличается от canonical Android asset.' }
        $ServerHash | Set-Content "$Out/$Frontend/deploy/wdtt-server.sha256" -Encoding ascii
    }
    foreach ($Component in @('service','cli','app')) {
        if (-not (Test-Path "$Out/$Component")) { continue }
        Copy-Item (Join-Path $Repo 'LICENSE') "$Out/$Component/LICENSE.txt"
        Copy-Item (Join-Path $Repo 'windows/THIRD_PARTY_NOTICES.md') "$Out/$Component/THIRD_PARTY_NOTICES.txt"
        Copy-Item (Join-Path $Repo 'windows/licenses/ZXing-LICENSE.md') "$Out/$Component/ZXing-LICENSE.txt"
        Copy-Item (Join-Path $Repo 'windows/licenses/WiX-DTF-LICENSE.md') "$Out/$Component/WiX-DTF-LICENSE.txt"
    }
    Copy-Item (Join-Path $Repo 'windows/licenses/Tailscale-WFP-LICENSE.md') "$Out/service/Tailscale-WFP-LICENSE.txt"
    Copy-Item (Join-Path $Transport 'THIRD_PARTY_NOTICES.md') "$Out/service/WARP-MASQUE-NOTICES.txt"
    (Get-FileHash "$Out/service/tarvis-client.exe" -Algorithm SHA256).Hash | Set-Content "$Out/service/tarvis-client.exe.sha256" -Encoding ascii
    if ($Architecture -eq 'x64') {
        $ManifestArguments = @('installer/harvest.py', $Out, "$Out/payload-manifest.json", '--create-manifest')
        if (-not $IncludeApp) { $ManifestArguments += '--runtime-only' }
        Run python (@('-X','utf8') + $ManifestArguments)
    }
    if ($SourceManifest) {
        if ($Architecture -ne 'x64' -or -not $IncludeApp) { throw 'Подготовка кандидата требует полного x64-пакета.' }
        Run python @('-X','utf8','scripts/source-manifest.py','--root',$Repo,'--manifest',$SourceManifest,
            '--payload-manifest',"$Out/payload-manifest.json",'--receipt',"$Out/build-source.json",'--release-mode',$ReleaseMode)
    }
    Complete-TarvisArtifactOutput $ArtifactOutput
    Write-Host "Тестовая сборка: $Published. Полный аудит публикации не выполнялся; это не release-ready."
} finally {
    Pop-Location
    Close-TarvisArtifactOutput $ArtifactOutput
}
