param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$Icon,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$PackageVersion,
    [AllowEmptyString()][ValidatePattern('^(|development|beta\.[1-9][0-9]{0,3})$')][string]$PackageLabel,
    [string]$Dotnet = 'dotnet',
    [string]$WebView2Installer,
    [switch]$OfflineWebView2
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($env:OS -ne 'Windows_NT'){throw 'Сборка установочного EXE требует Windows.'}
if ($WebView2Installer -and -not $OfflineWebView2) { throw 'Локальный WebView2Installer используется только с -OfflineWebView2.' }
. (Join-Path $PSScriptRoot 'package-version.ps1')
$metadata = Get-TarvisPackageVersion
if (-not $PSBoundParameters.ContainsKey('PackageVersion')) { $PackageVersion = $metadata.Version }
if (-not $PSBoundParameters.ContainsKey('PackageLabel')) { $PackageLabel = $metadata.Label }
$msi=(Resolve-Path -LiteralPath $Package).Path;$logo=(Resolve-Path -LiteralPath $Icon).Path
if([IO.Path]::GetExtension($msi) -ne '.msi'){throw 'Нужен локальный MSI.'}
$out=[IO.Path]::GetFullPath($OutputDirectory)
. (Join-Path $PSScriptRoot '../scripts/artifact-output.ps1')
if($msi.StartsWith($out+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or $logo.StartsWith($out+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Входные файлы должны находиться вне каталога результата.'}
$hash=(Get-FileHash $msi).Hash.ToLowerInvariant()
# Bind repair to the actual MSI identity, not just an equal assembly version.
$installer=$database=$view=$record=$null
try {
    $installer=New-Object -ComObject WindowsInstaller.Installer
    $database=$installer.OpenDatabase($msi,0)
    $view=$database.OpenView("SELECT ``Value`` FROM ``Property`` WHERE ``Property``='ProductCode'")
    $view.Execute() | Out-Null
    $record=$view.Fetch()
    if (!$record) { throw 'В MSI отсутствует ProductCode.' }
    $productCode=([guid]$record.StringData(1)).ToString('D')
} finally {
    foreach($object in @($record,$view,$database,$installer)) {
        if ($null -ne $object -and [Runtime.InteropServices.Marshal]::IsComObject($object)) { [Runtime.InteropServices.Marshal]::ReleaseComObject($object) | Out-Null }
    }
}
$ArtifactOutput=New-TarvisArtifactOutput $out 'setup-x64'
$stage=Join-Path $ArtifactOutput.Stage 'work'
try{
    New-Item -ItemType Directory -Path $stage | Out-Null
    $webview = Join-Path $stage 'MicrosoftEdgeWebView2RuntimeInstallerX64.exe'
    if ($OfflineWebView2) { & (Join-Path $PSScriptRoot 'prepare-webview2.ps1') -Destination $webview -Installer $WebView2Installer }
    $pinPath = Join-Path $PSScriptRoot 'webview2-artifact.json'
    $pinHash = (Get-FileHash $pinPath).Hash
    $wintunPin = Get-Content (Join-Path $PSScriptRoot '../../go_client/wintun-artifacts.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $publish = Join-Path $stage 'publish'
    $project=Join-Path $PSScriptRoot '../src/Tarvis.Setup/Tarvis.Setup.csproj'
    $mode = if ($OfflineWebView2) { 'true' } else { 'false' }
    & $Dotnet publish $project -c Release -r win-x64 --self-contained true -p:RestoreLockedMode=true "-p:InstallerPackage=$msi" "-p:InstallerIcon=$logo" "-p:InstallerHash=$hash" "-p:InstallerProductCode=$productCode" "-p:WebView2Installer=$webview" "-p:OfflineWebView2=$mode" "-p:WintunHash=$($wintunPin.dll.amd64)" -o $publish
    if($LASTEXITCODE){throw 'Сборка установщика не прошла.'}
    $files=@(Get-ChildItem $publish -File)
    if($files.Count -ne 1 -or $files[0].Name -ne 'Tarvis.Setup.exe'){throw 'Публикация должна содержать ровно один EXE.'}
    if((Get-FileHash $msi).Hash.ToLowerInvariant() -ne $hash){throw 'MSI изменился во время упаковки.'}
    if((Get-FileHash $pinPath).Hash -ne $pinHash){throw 'Закрепление WebView2 изменилось во время упаковки.'}
    $suffix=if($PackageLabel){"-$PackageLabel"}else{''}
    $variant = if ($OfflineWebView2) { '-offline' } else { '' }
    $name="TARVIS-$PackageVersion-x64$suffix$variant-setup.exe"
    $exe=Join-Path $ArtifactOutput.Stage $name;Move-Item $files[0].FullName $exe
    (Get-FileHash $exe).Hash.ToLowerInvariant()|Set-Content ($exe+'.sha256') -Encoding ascii
    Remove-Item -LiteralPath $stage -Recurse -Force
    Complete-TarvisArtifactOutput $ArtifactOutput
    Write-Host "Создан единый установочный EXE: $(Join-Path $out $name)"
}finally{Close-TarvisArtifactOutput $ArtifactOutput}
