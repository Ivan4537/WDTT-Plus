Set-StrictMode -Version Latest

# Только результаты, созданные этим механизмом. Пользовательские каталоги и
# старые немаркированные пакеты никогда не удаляются/не заменяются автоматически.
function Test-TarvisArtifactPath([string]$Path) {
    # Test-Path может не видеть junction с отсутствующей целью. Наличие записи
    # в родительском каталоге важнее доступности её цели.
    if (Test-Path -LiteralPath $Path) { return $true }
    $parent = [IO.Path]::GetDirectoryName($Path)
    if (-not $parent -or -not (Test-Path -LiteralPath $parent)) { return $false }
    $name = [IO.Path]::GetFileName($Path)
    return (@(Get-ChildItem -LiteralPath $parent -Force -ErrorAction Stop | Where-Object { $_.Name -eq $name }).Count -gt 0)
}
function Assert-TarvisArtifactTree([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
    $ancestor = $item
    while ($ancestor) {
        if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Результат сборки проходит через ссылку или junction.' }
        $ancestor = if ($ancestor -is [IO.DirectoryInfo]) { $ancestor.Parent } else { $ancestor.Directory }
    }
    foreach ($entry in @(Get-ChildItem -LiteralPath $Path -Force -Recurse -ErrorAction Stop)) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Ссылка внутри результатов сборки: автоматическая очистка запрещена.' }
    }
}
function Assert-TarvisArtifactOwner([string]$Path, [string]$Kind) {
    Assert-TarvisArtifactTree $Path
    $marker = Join-Path $Path '.wdtt-artifact.json'
    if (-not (Test-Path -LiteralPath $marker -PathType Leaf)) { throw 'Каталог не отмечен как результат этой сборки. Выберите другой каталог.' }
    $value = Get-Content -LiteralPath $marker -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($value.format -ne 1 -or $value.kind -ne $Kind) { throw 'Владелец каталога результатов не подтверждён.' }
}
function New-TarvisArtifactOutput([string]$Directory, [ValidateSet('payload-x64','payload-arm64','msi-x64','setup-x64','release-x64')][string]$Kind) {
    $published = [IO.Path]::GetFullPath($Directory)
    $parent = [IO.Path]::GetDirectoryName($published)
    if (-not $parent -or -not [IO.Path]::GetFileName($published)) { throw 'Нужен отдельный каталог результатов.' }
    # Проверяем существующих предков до создания папки/файла блокировки.
    $ancestor = [IO.DirectoryInfo]::new($parent)
    while ($ancestor) {
        if ((Test-TarvisArtifactPath $ancestor.FullName) -and ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Результат сборки проходит через ссылку или junction.' }
        $ancestor = $ancestor.Parent
    }
    if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -ErrorAction Stop | Out-Null }
    $lockPath = $published + '.build.lock'
    if (Test-TarvisArtifactPath $lockPath) {
        if ((Get-Item -LiteralPath $lockPath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Небезопасная блокировка сборки.' }
    }
    $lock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    $stage = $published + '.staging-' + [guid]::NewGuid().ToString('N')
    try {
        foreach ($path in @($published, ($published + '.previous'))) {
            if (Test-TarvisArtifactPath $path) { Assert-TarvisArtifactOwner $path $Kind }
        }
        $pending = $published + '.pending'
        if (Test-TarvisArtifactPath $pending) {
            Assert-TarvisArtifactOwner $pending $Kind
            if (Test-Path -LiteralPath $published) {
                if (Test-Path -LiteralPath ($published + '.previous')) { Remove-Item -LiteralPath ($published + '.previous') -Recurse -Force -ErrorAction Stop }
                [IO.Directory]::Move($pending, ($published + '.previous'))
            } else { [IO.Directory]::Move($pending, $published) }
        }
        # Блокировка исключает другой запуск для этого результата. После
        # аварии удаляем лишь помеченные папки своего точного имени/формата.
        $pattern = '^' + [regex]::Escape([IO.Path]::GetFileName($published)) + '\.staging-[0-9a-f]{32}$'
        foreach ($old in @(Get-ChildItem -LiteralPath $parent -Directory -Force)) {
            if ($old.Name -match $pattern) {
                Assert-TarvisArtifactOwner $old.FullName $Kind
                Remove-Item -LiteralPath $old.FullName -Recurse -Force -ErrorAction Stop
            }
        }
        New-Item -ItemType Directory -Path $stage -ErrorAction Stop | Out-Null
        @{ format=1; kind=$Kind } | ConvertTo-Json -Compress | Set-Content -LiteralPath (Join-Path $stage '.wdtt-artifact.json') -Encoding UTF8
        return [pscustomobject]@{ Published=$published; Previous=($published+'.previous'); Stage=$stage; Kind=$Kind; Lock=$lock; Complete=$false }
    } catch {
        try {
            if (Test-Path -LiteralPath $stage) { Assert-TarvisArtifactTree $stage; Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop }
        } finally { $lock.Dispose() }
        throw
    }
}
function Complete-TarvisArtifactOutput($Output) {
    Assert-TarvisArtifactTree $Output.Stage
    if (@(Get-ChildItem -LiteralPath $Output.Stage -File -Recurse | Where-Object { $_.Name -ne '.wdtt-artifact.json' }).Count -eq 0) { throw 'Пустая сборка не заменяет проверенный результат.' }
    @{ format=1; kind=$Output.Kind } | ConvertTo-Json -Compress | Set-Content -LiteralPath (Join-Path $Output.Stage '.wdtt-artifact.json') -Encoding UTF8
    foreach ($path in @($Output.Published, $Output.Previous)) {
        if (Test-TarvisArtifactPath $path) { Assert-TarvisArtifactOwner $path $Output.Kind }
    }
    # Directory.Move переименовывает каталог целиком. Move-Item на Windows может
    # начать перенос по файлам и оставить старую сборку без манифеста, если EXE/MSI
    # открыт другим процессом. При блокировке безопасно прерываем замену.
    # Если есть старый результат, он сохраняется до успешного переименования.
    $backup = $Output.Published + '.pending'
    if (Test-TarvisArtifactPath $backup) { throw 'Предыдущая замена результата ещё не завершена.' }
    if (Test-Path -LiteralPath $Output.Published) { [IO.Directory]::Move($Output.Published, $backup) }
    try { [IO.Directory]::Move($Output.Stage, $Output.Published) }
    catch {
        if (Test-Path -LiteralPath $backup) { [IO.Directory]::Move($backup, $Output.Published) }
        throw
    }
    $Output.Complete = $true
    if (Test-Path -LiteralPath $backup) {
        if (Test-Path -LiteralPath $Output.Previous) { Remove-Item -LiteralPath $Output.Previous -Recurse -Force -ErrorAction Stop }
        [IO.Directory]::Move($backup, $Output.Previous)
    }
}
function Close-TarvisArtifactOutput($Output) {
    try {
        if (Test-Path -LiteralPath $Output.Stage) {
            Assert-TarvisArtifactTree $Output.Stage
            Remove-Item -LiteralPath $Output.Stage -Recurse -Force -ErrorAction Stop
        }
    } finally { $Output.Lock.Dispose() }
}
