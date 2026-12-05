Set-StrictMode -Version Latest

function Get-TarvisSignArguments([string]$Thumbprint, [uri]$Timestamp, [string]$Store) {
    if ($Thumbprint -notmatch '^[a-fA-F0-9]{40}$' -or $Timestamp.Scheme -ne 'https' -or -not $Timestamp.Host -or
        $Timestamp.UserInfo -or $Timestamp.Fragment -or $Store -notin @('CurrentUser','LocalMachine')) { throw 'Недопустимые параметры подписи выпуска.' }
    $arguments = @('sign','/s','My','/sha1',$Thumbprint,'/fd','SHA256','/tr',$Timestamp.AbsoluteUri,'/td','SHA256')
    if ($Store -eq 'LocalMachine') { $arguments += '/sm' }
    return $arguments
}
function Get-TarvisCertificateSha256($Certificate) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { return [Convert]::ToHexString($algorithm.ComputeHash($Certificate.RawData)).ToLowerInvariant() }
    finally { $algorithm.Dispose() }
}
function Assert-TarvisSigningCertificate($Certificate, [string]$Thumbprint, [string]$Sha256) {
    if ($Thumbprint -notmatch '^[a-fA-F0-9]{40}$' -or $Sha256 -notmatch '^[a-fA-F0-9]{64}$' -or
        -not $Certificate.HasPrivateKey -or $Certificate.Thumbprint -ne $Thumbprint -or
        (Get-TarvisCertificateSha256 $Certificate) -ne $Sha256 -or
        $Certificate.NotBefore.ToUniversalTime() -gt [DateTime]::UtcNow -or $Certificate.NotAfter.ToUniversalTime() -le [DateTime]::UtcNow) {
        throw 'Нужен действующий сертификат с закрытым ключом и точными отпечатками издателя.'
    }
    $eku = @($Certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' })
    if ($eku.Count -ne 1 -or '1.3.6.1.5.5.7.3.3' -notin @($eku[0].EnhancedKeyUsages | ForEach-Object { $_.Value })) { throw 'Сертификат не разрешён для подписи кода.' }
}
function Initialize-TarvisAssemblyMetadataReader {
    if ('TarvisReleaseMetadata' -as [type]) { return }
    # PE читается как данные: сборка кандидата не загружается и не исполняется.
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
public static class TarvisReleaseMetadata {
    public static string Read(string path, string key, bool allowMissing = false) {
        using (var stream = File.OpenRead(path)) using (var pe = new PEReader(stream)) {
            var reader = pe.GetMetadataReader(); string result = null; int count = 0;
            foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes()) {
                var attribute = reader.GetCustomAttribute(handle);
                if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
                var member = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
                if (member.Parent.Kind != HandleKind.TypeReference) continue;
                var type = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
                if (reader.GetString(type.Namespace) != "System.Reflection" || reader.GetString(type.Name) != "AssemblyMetadataAttribute") continue;
                var blob = reader.GetBlobReader(attribute.Value);
                if (blob.ReadUInt16() != 1) throw new InvalidDataException();
                string name = blob.ReadSerializedString(), value = blob.ReadSerializedString();
                if (blob.ReadUInt16() != 0 || blob.RemainingBytes != 0) throw new InvalidDataException();
                if (name == key) { count++; result = value; }
            }
            if (count == 0 && allowMissing) return "";
            if (count != 1) throw new InvalidDataException("Missing or duplicate assembly metadata");
            return result;
        }
    }
}
'@
}
function Get-TarvisOwnBinaries([string]$Payload) {
    Assert-TarvisArtifactTree $Payload
    $files = @(Get-ChildItem -LiteralPath $Payload -File -Recurse | Where-Object {
        $_.Name -match '^(Tarvis\.[A-Za-z0-9.]+\.(exe|dll)|tarvisctl\.(exe|dll)|tarvis-client\.exe)$'
    } | Sort-Object FullName)
    if ($files.Count -eq 0) { throw 'В пакете отсутствуют собственные файлы TARVIS.' }
    foreach ($required in @('service/Tarvis.Service.exe','service/Tarvis.Service.dll','service/tarvis-client.exe','cli/tarvisctl.exe','cli/tarvisctl.dll','app/Tarvis.App.exe','app/Tarvis.App.dll')) {
        if ([IO.Path]::GetFullPath((Join-Path $Payload $required)) -notin $files.FullName) { throw 'Выпуск требует полного x64-пакета с интерфейсом, службой и CLI.' }
    }
    return $files
}
function Assert-TarvisPublisherSignature([string]$Path, [string]$Thumbprint, [string]$Sha256, [bool]$RequireTimestamp) {
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $Thumbprint -or
        ($Sha256 -and (Get-TarvisCertificateSha256 $signature.SignerCertificate) -ne $Sha256)) { throw "Проверка издателя не пройдена: $([IO.Path]::GetFileName($Path))" }
    if ($RequireTimestamp -and $null -eq $signature.TimeStamperCertificate) { throw 'Подпись выпуска не содержит проверенной отметки времени.' }
}
function Set-TarvisFileHash([string]$Path) {
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($Path + '.sha256', $hash + "`n", [Text.Encoding]::ASCII)
}
function Assert-TarvisSidecar([string]$Path) {
    $file = Get-Item -LiteralPath ($Path + '.sha256') -Force
    if ($file.Length -gt 100 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Недопустимая контрольная сумма выпуска.' }
    $expected = [IO.File]::ReadAllText($file.FullName).Trim()
    if ($expected -notmatch '^[a-f0-9]{64}$' -or $expected -ne (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash) { throw 'Контрольная сумма выпуска устарела.' }
}
function Assert-TarvisReleaseCandidate([string]$Path, [string]$Directory, [string]$Name) {
    if ([IO.Path]::GetFullPath($Path) -ne [IO.Path]::GetFullPath((Join-Path $Directory $Name))) { throw 'Упаковщик вернул файл вне собственного каталога операции.' }
    Assert-TarvisArtifactTree $Directory
    $file = Get-Item -LiteralPath $Path -Force
    if ($file -isnot [IO.FileInfo] -or $file.Length -lt 1) { throw 'Упаковщик не создал готовый файл.' }
}
function Assert-TarvisReleasePayload([string]$Payload, [string[]]$Names, [hashtable]$Foreign) {
    Assert-TarvisArtifactTree $Payload
    $current = @(Get-ChildItem -LiteralPath $Payload -File -Recurse | Where-Object { $_.FullName -ne [IO.Path]::GetFullPath((Join-Path $Payload 'service/tarvis-client.exe.sha256')) } | ForEach-Object { $_.FullName } | Sort-Object)
    if ($null -ne (Compare-Object $Names $current)) { throw 'Состав рабочей копии изменился во время выпуска.' }
    foreach ($file in $Foreign.Keys) { if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $Foreign[$file]) { throw 'При выпуске изменился сторонний компонент или файл данных.' } }
}
function Assert-TarvisReleaseMode([string]$Label, [string]$PublisherSha256, [ValidateSet('authenticode','unsigned-beta','unsigned-stable')][string]$ReleaseMode) {
    if ($ReleaseMode -eq 'authenticode' -and $PublisherSha256 -notmatch '^[a-fA-F0-9]{64}$') { throw 'Для Authenticode требуется SHA-256 издателя.' }
    if ($ReleaseMode -in @('unsigned-beta','unsigned-stable') -and $PublisherSha256) { throw 'Неподписанный выпуск не принимает отпечаток Authenticode.' }
    if ($ReleaseMode -eq 'unsigned-beta' -and $Label -notmatch '^beta\.[1-9][0-9]{0,3}$') { throw 'Unsigned-beta требует бета-версию.' }
    if ($ReleaseMode -eq 'unsigned-stable' -and $Label) { throw 'Unsigned-stable требует версию без суффикса.' }
}
function Invoke-TarvisReleaseSequence([string]$Payload, $Output, [string]$Version, [string]$Label, [string]$PublisherSha256, [hashtable]$Steps, [ValidateSet('authenticode','unsigned-beta','unsigned-stable')][string]$ReleaseMode = 'authenticode', [Parameter(Mandatory)][string]$ReleaseDate) {
    if ($Version -notmatch '^[1-9][0-9]{0,2}\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,4})$' -or
        $Label -notmatch '^(|beta\.[1-9][0-9]{0,3})$') { throw 'Нужны версия и канал выпуска.' }
    Assert-TarvisReleaseMode $Label $PublisherSha256 $ReleaseMode
    $parsedDate = [datetime]::MinValue
    if ($ReleaseDate -notmatch '\A[0-9]{2}\.[0-9]{2}\.[0-9]{4}\z' -or
        -not [datetime]::TryParseExact($ReleaseDate, 'dd.MM.yyyy', [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$parsedDate)) { throw 'Нужна действительная дата выпуска ДД.ММ.ГГГГ.' }
    foreach ($step in @('VerifyPayload','Sign','Manifest','Package','Setup','Verify','Provenance')) { if ($Steps[$step] -isnot [scriptblock]) { throw 'Не задан обязательный шаг выпуска.' } }
    Assert-TarvisArtifactOwner $Output.Stage 'release-x64'
    $work = Join-Path $Output.Stage 'work'
    if (-not [IO.Path]::GetFullPath($Payload).StartsWith($work + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Подписывается только отдельная рабочая копия внутри операции выпуска.' }
    & $Steps.VerifyPayload $Payload
    $own = @(Get-TarvisOwnBinaries $Payload)
    $names = @(Get-ChildItem -LiteralPath $Payload -File -Recurse | Where-Object { $_.FullName -ne [IO.Path]::GetFullPath((Join-Path $Payload 'service/tarvis-client.exe.sha256')) } | ForEach-Object { $_.FullName } | Sort-Object)
    $foreign = @{}
    foreach ($file in @(Get-ChildItem -LiteralPath $Payload -File -Recurse)) {
        if ($file.FullName -notin $own.FullName -and $file.FullName -ne [IO.Path]::GetFullPath((Join-Path $Payload 'payload-manifest.json')) -and $file.FullName -ne [IO.Path]::GetFullPath((Join-Path $Payload 'service/tarvis-client.exe.sha256'))) {
            $foreign[$file.FullName] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        }
    }
    if ($ReleaseMode -eq 'authenticode') { foreach ($file in $own) { & $Steps.Sign $file.FullName } }
    Set-TarvisFileHash (Join-Path $Payload 'service/tarvis-client.exe')
    Assert-TarvisReleasePayload $Payload $names $foreign
    & $Steps.Manifest $Payload
    $suffix = if ($Label) { "-$Label" } else { '' }
    $name = "TARVIS-$Version-x64$suffix"
    $msiDirectory = Join-Path $work 'msi'
    $msi = [string](& $Steps.Package $Payload $msiDirectory)
    Assert-TarvisReleaseCandidate $msi $msiDirectory ($name + '.msi')
    if ($ReleaseMode -eq 'authenticode') { & $Steps.Sign $msi }; Set-TarvisFileHash $msi
    $msiHash = (Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash
    # Запрещаем запись/удаление MSI, пока упаковщик встраивает его в EXE.
    $lockedMsi = [IO.File]::Open($msi, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $setupDirectory = Join-Path $work 'setup'
        $setup = [string](& $Steps.Setup $msi $setupDirectory)
        if ((Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash -ne $msiHash) { throw 'MSI изменился при упаковке установочного EXE.' }
    } finally { $lockedMsi.Dispose() }
    Assert-TarvisReleaseCandidate $setup $setupDirectory ($name + '-setup.exe')
    if ($ReleaseMode -eq 'authenticode') { & $Steps.Sign $setup }; Set-TarvisFileHash $setup
    & $Steps.Verify $Payload $msi $setup
    Assert-TarvisReleasePayload $Payload $names $foreign
    foreach ($file in @($msi, $setup)) {
        Assert-TarvisSidecar $file
        Copy-Item -LiteralPath $file -Destination $Output.Stage
        Copy-Item -LiteralPath ($file + '.sha256') -Destination $Output.Stage
    }
    Copy-Item -LiteralPath (Join-Path $Payload 'payload-manifest.json') -Destination $Output.Stage
    $assets = @{}
    foreach ($file in @(Get-ChildItem -LiteralPath $Output.Stage -File | Where-Object { $_.Extension -in @('.exe','.msi') })) {
        $assets[$file.Name] = @{ bytes=$file.Length; sha256=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    }
    & $Steps.Provenance $Output.Stage
    $source = Join-Path $Output.Stage 'build-source.json'
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw 'Отсутствует происхождение исходников кандидата.' }
    @{ format=3; purpose='release-candidate'; release_mode=$ReleaseMode; authenticode=($ReleaseMode -eq 'authenticode'); publication_ready=$false; version=($Version+$suffix); release_date=$ReleaseDate;
        publisher_sha256=$PublisherSha256.ToLowerInvariant(); assets=$assets;
        build_source_sha256=(Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $Output.Stage 'release-manifest.json') -Encoding utf8
    Assert-TarvisArtifactTree $work
    Remove-Item -LiteralPath $work -Recurse -Force
    Complete-TarvisArtifactOutput $Output
}
