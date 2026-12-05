param([Parameter(Mandatory)][string]$Destination, [string]$Installer)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:OS -ne 'Windows_NT') { throw 'Проверка подписи Microsoft требует Windows.' }
$pin = Get-Content (Join-Path $PSScriptRoot 'webview2-artifact.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$uri = [uri]$pin.url
if ($pin.architecture -ne 'x64' -or $uri.Scheme -ne 'https' -or $uri.Host -ne 'msedge.sf.dl.delivery.mp.microsoft.com' -or $pin.sha256 -notmatch '^[a-f0-9]{64}$' -or $pin.bytes -lt 50MB -or $pin.bytes -gt 512MB) { throw 'Некорректное закрепление офлайн-пакета WebView2.' }
if (Test-Path -LiteralPath $Destination) { throw 'Файл результата WebView2 уже существует.' }
try {
    if ($Installer) {
        Copy-Item -LiteralPath (Resolve-Path -LiteralPath $Installer) -Destination $Destination
    } else {
        $handler = [Net.Http.HttpClientHandler]::new(); $handler.AllowAutoRedirect = $false
        $client = [Net.Http.HttpClient]::new($handler); $client.Timeout = [TimeSpan]::FromMinutes(5)
        $deadline = [Threading.CancellationTokenSource]::new([TimeSpan]::FromMinutes(5))
        try {
            $response = $client.GetAsync($uri, [Net.Http.HttpCompletionOption]::ResponseHeadersRead, $deadline.Token).GetAwaiter().GetResult()
            try {
                if ([int]$response.StatusCode -ne 200 -or ($response.Content.Headers.ContentLength -and $response.Content.Headers.ContentLength -ne $pin.bytes)) { throw 'Загрузка закреплённого WebView2 отклонена.' }
                $inputStream = $response.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
                $output = [IO.File]::Open($Destination, [IO.FileMode]::CreateNew)
                try {
                    $buffer = [byte[]]::new(128KB); $total = 0L
                    while (($count = $inputStream.ReadAsync($buffer, 0, $buffer.Length, $deadline.Token).GetAwaiter().GetResult()) -gt 0) {
                        $total += $count
                        if ($total -gt $pin.bytes) { throw 'Размер WebView2 превышает закреплённый предел.' }
                        $output.Write($buffer, 0, $count)
                    }
                } finally { $output.Dispose(); $inputStream.Dispose() }
            } finally { $response.Dispose() }
        } finally { $deadline.Dispose(); $client.Dispose(); $handler.Dispose() }
    }
    if ((Get-Item -LiteralPath $Destination).Length -ne $pin.bytes -or (Get-FileHash -LiteralPath $Destination -Algorithm SHA256).Hash.ToLowerInvariant() -ne $pin.sha256) { throw 'Хеш или размер офлайн-пакета WebView2 не совпал.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $Destination
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false) -ne 'Microsoft Corporation') { throw 'Подпись Microsoft у офлайн-пакета WebView2 не прошла проверку.' }
    $stream = [IO.File]::OpenRead($Destination)
    try {
        $reader = [IO.BinaryReader]::new($stream)
        if ($reader.ReadUInt16() -ne 0x5a4d) { throw 'WebView2 не является исполняемым файлом.' }
        $stream.Position = 0x3c; $offset = $reader.ReadUInt32()
        if ($offset -gt 1MB) { throw 'Некорректный заголовок WebView2.' }
        $stream.Position = $offset
        # Официальный автономный контейнер Microsoft может использовать x86-загрузчик
        # для встроенного x64-пакета; архитектура payload закреплена URL и SHA-256.
        if ($reader.ReadUInt32() -ne 0x4550) { throw 'Некорректный формат WebView2.' }
    } finally { $stream.Dispose() }
    Write-Host 'Офлайн-пакет WebView2 x64: проверены размер, SHA-256 и подпись Microsoft.'
} catch {
    if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Force }
    throw
}
