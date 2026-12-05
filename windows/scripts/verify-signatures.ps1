#Requires -Version 7.2
param([Parameter(Mandatory)][string]$ArtifactDirectory, [Parameter(Mandatory)][string]$PublisherThumbprint,
    [AllowEmptyString()][ValidatePattern('^(|[A-Fa-f0-9]{64})$')][string]$UpdatePublisherSha256 = '', [string]$SetupExe,
    [string]$Package, [switch]$RequireTimestamp)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($PublisherThumbprint -notmatch '^[A-Fa-f0-9]{40}$') { throw 'Требуется ожидаемый отпечаток сертификата издателя' }
$Root = (Resolve-Path $ArtifactDirectory).Path
. (Join-Path $PSScriptRoot 'artifact-output.ps1')
. (Join-Path $PSScriptRoot 'release-tools.ps1')
function Check-Publisher([string]$Path) {
    Assert-TarvisPublisherSignature $Path $PublisherThumbprint $UpdatePublisherSha256 ([bool]$RequireTimestamp)
}
# Этот издатель применяется только к собственным исполняемым файлам. Компонентам
# Microsoft/WireGuard нужны отдельные манифесты официальных источников и издателей.
foreach ($File in @(Get-TarvisOwnBinaries $Root)) { Check-Publisher $File.FullName }
if ($Package) {
    $Msi = (Resolve-Path -LiteralPath $Package).Path
    if ([IO.Path]::GetFileName($Msi) -notmatch '^TARVIS-\d+\.\d+\.\d+-x64(-beta\.[1-9][0-9]{0,3})?\.msi$') { throw 'Нужен MSI релиза Windows.' }
    Check-Publisher $Msi; Assert-TarvisSidecar $Msi
}
if ($SetupExe) {
    $Setup = (Resolve-Path -LiteralPath $SetupExe).Path
    if ([IO.Path]::GetFileName($Setup) -notmatch '^TARVIS-\d+\.\d+\.\d+-x64(-beta\.[1-9][0-9]{0,3})?-setup\.exe$') { throw 'Нужен установочный EXE релиза Windows.' }
    if (-not $UpdatePublisherSha256) { throw 'Для установщика укажите UpdatePublisherSha256, совпадающий с параметром сборки приложения.' }
    Check-Publisher $Setup
    if ($Package -and [IO.Path]::GetFileName($Setup) -ne ([IO.Path]::GetFileNameWithoutExtension($Msi) + '-setup.exe')) { throw 'MSI и EXE относятся к разным версиям выпуска.' }
    $NameMatch = [regex]::Match([IO.Path]::GetFileName($Setup), '^TARVIS-(\d+\.\d+\.\d+)-x64(-beta\.[1-9][0-9]{0,3})?-setup\.exe$')
    $Info = [Diagnostics.FileVersionInfo]::GetVersionInfo($Setup)
    $ExpectedVersion = $NameMatch.Groups[1].Value + $NameMatch.Groups[2].Value
    if ($Info.FileVersion -ne ($NameMatch.Groups[1].Value + '.0') -or $Info.ProductVersion -ne $ExpectedVersion -or $Info.ProductName -ne 'TARVIS' -or $Info.CompanyName -ne 'Ivan4537') { throw 'Метаданные подписанного установщика не соответствуют имени пакета TARVIS.' }
    $Sidecar = $Setup + '.sha256'
    if (-not (Test-Path -LiteralPath $Sidecar -PathType Leaf) -or (Get-Item -LiteralPath $Sidecar).Length -gt 256) { throw 'Нет контрольной суммы подписанного установщика.' }
    $Expected = ([IO.File]::ReadAllText($Sidecar)).Trim()
    if ($Expected -notmatch '^[A-Fa-f0-9]{64}$' -or $Expected -ne (Get-FileHash -LiteralPath $Setup -Algorithm SHA256).Hash) { throw 'Контрольная сумма устарела: обновите её после подписи установщика.' }
}
