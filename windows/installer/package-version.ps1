# Единственный источник версии/канала — метаданные приложения.
function Get-TarvisPackageVersion {
    $path = Join-Path $PSScriptRoot '../Directory.Build.props'
    [xml]$props = Get-Content -LiteralPath $path -Raw -Encoding UTF8
    $file = [string]$props.Project.PropertyGroup.FileVersion
    $info = [string]$props.Project.PropertyGroup.InformationalVersion
    $releaseDate = [string]$props.Project.PropertyGroup.ReleaseDate
    $parsedDate = [datetime]::MinValue
    if ($releaseDate -notmatch '\A[0-9]{2}\.[0-9]{2}\.[0-9]{4}\z' -or
        -not [datetime]::TryParseExact($releaseDate, 'dd.MM.yyyy', [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$parsedDate)) { throw 'Дата выпуска должна быть действительной датой ДД.ММ.ГГГГ.' }
    if ($file -notmatch '^([1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,4})\.0$') { throw 'Некорректная версия файла приложения.' }
    $version = [version]$file
    if ($version.Major -gt 255 -or $version.Minor -gt 255 -or $version.Build -gt 65535) { throw 'Версия превышает ограничения MSI.' }
    $package = $version.ToString(3)
    if ($info -notmatch ('^' + [regex]::Escape($package) + '(?:-(development|beta\.[1-9][0-9]{0,3}))?$')) { throw 'Версия пакета расходится с метаданными приложения.' }
    $label = if ($Matches.ContainsKey(1)) { [string]$Matches[1] } else { '' }
    [pscustomobject]@{ Version = $package; Label = $label; ReleaseDate = $releaseDate }
}
