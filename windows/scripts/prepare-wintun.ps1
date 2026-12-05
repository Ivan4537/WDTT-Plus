param(
    [Parameter(Mandatory)][ValidateSet('x64','arm64')][string]$Architecture,
    [Parameter(Mandatory)][string]$Destination,
    [string]$Archive
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'Проверка подписи Wintun требует Windows.' }
Add-Type -AssemblyName System.Net.Http
Add-Type -AssemblyName System.IO.Compression.FileSystem
$Repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$Manifest = Get-Content (Join-Path $Repo 'go_client/wintun-artifacts.json') -Raw | ConvertFrom-Json
$Machine = if ($Architecture -eq 'x64') { 'amd64' } else { 'arm64' }
$Temporary = Join-Path ([IO.Path]::GetTempPath()) ('tarvis-wintun-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $Temporary | Out-Null
try {
    if (-not $Archive) {
        $Archive = Join-Path $Temporary 'wintun.zip'
        $Handler = [Net.Http.HttpClientHandler]::new()
        $Handler.AllowAutoRedirect = $false
        $Client = [Net.Http.HttpClient]::new($Handler)
        $Client.Timeout = [TimeSpan]::FromSeconds(45)
        $Client.MaxResponseContentBufferSize = 8MB
        try {
            $Response = $Client.GetAsync([string]$Manifest.url).GetAwaiter().GetResult()
            try {
                if ([int]$Response.StatusCode -ne 200) { throw 'Загрузка официального Wintun отклонена.' }
                $Bytes = $Response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
                [IO.File]::WriteAllBytes($Archive, $Bytes)
            } finally { $Response.Dispose() }
        } finally { $Client.Dispose(); $Handler.Dispose() }
    }
    if ((Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash -ne $Manifest.sha256) { throw 'Хеш архива Wintun не совпал.' }
    $Zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $Archive))
    try {
        foreach ($Item in @(
            @{ Entry="wintun/bin/$Machine/wintun.dll"; Name='wintun.dll'; Hash=$Manifest.dll.$Machine },
            @{ Entry='wintun/LICENSE.txt'; Name='Wintun-LICENSE.txt'; Hash=$Manifest.licenseSha256 }
        )) {
            $Entry = $Zip.GetEntry($Item.Entry)
            if (-not $Entry -or $Entry.Length -gt 4MB) { throw 'Некорректный состав архива Wintun.' }
            $Path = Join-Path $Temporary $Item.Name
            [IO.Compression.ZipFileExtensions]::ExtractToFile($Entry, $Path, $false)
            if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Item.Hash) { throw 'Хеш содержимого Wintun не совпал.' }
        }
    } finally { $Zip.Dispose() }
    $Dll = Join-Path $Temporary 'wintun.dll'
    $Signature = Get-AuthenticodeSignature -LiteralPath $Dll
    if ($Signature.Status -ne 'Valid' -or $Signature.SignerCertificate.Subject -notmatch '(^|,\s*)O=WireGuard LLC(,|$)') {
        throw 'Подпись официального Wintun не прошла проверку.'
    }
    New-Item -ItemType Directory -Force $Destination | Out-Null
    Copy-Item -LiteralPath $Dll -Destination (Join-Path $Destination 'wintun.dll')
    Copy-Item -LiteralPath (Join-Path $Temporary 'Wintun-LICENSE.txt') -Destination (Join-Path $Destination 'Wintun-LICENSE.txt')
    Write-Host "Wintun $($Manifest.version): проверены архив, DLL, лицензия и Authenticode."
} finally { Remove-Item -LiteralPath $Temporary -Recurse -Force }
