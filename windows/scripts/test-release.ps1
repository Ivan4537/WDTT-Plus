#Requires -Version 7.2
param([string]$MetadataFixtureDirectory)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'artifact-output.ps1')
. (Join-Path $PSScriptRoot 'release-tools.ps1')
$root = Join-Path ([IO.Path]::GetTempPath()) ('tarvis-release-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$checks = 0
function Check([bool]$value) { if (-not $value) { throw 'Не прошла проверка подписанного конвейера выпуска.' }; $script:checks++ }
function MustFail([scriptblock]$operation) { $failed=$false; try { & $operation | Out-Null } catch { $failed=$true }; Check $failed }
function Text([string]$path,[string]$value) { [IO.File]::WriteAllText($path,$value) }
function Fixture([string]$outputPath) {
    $output = New-TarvisArtifactOutput $outputPath 'release-x64'
    $payload = Join-Path $output.Stage 'work/payload'
    foreach ($directory in @('app','cli','service')) { New-Item -ItemType Directory -Path (Join-Path $payload $directory) -Force | Out-Null }
    foreach ($name in @('app/Tarvis.App.exe','app/Tarvis.App.dll','app/Tarvis.Core.dll','cli/tarvisctl.exe','cli/tarvisctl.dll','service/Tarvis.Service.exe','service/Tarvis.Service.dll','service/tarvis-client.exe','service/wintun.dll','app/Microsoft.UI.Xaml.dll')) { Text (Join-Path $payload $name) ('fixture-'+$name) }
    Text (Join-Path $payload 'payload-manifest.json') 'before-signatures'
    return @{ Output=$output; Payload=$payload }
}
function Steps {
    return @{
        VerifyPayload = { param($payload) $script:events.Add('input'); if($script:fault -eq 'input'){throw 'fixture input rejected'} }
        Sign = { param($path)
            $script:events.Add('sign:'+ [IO.Path]::GetFileName($path))
            if($script:fault -eq 'sign' -or ($script:fault -eq 'msi' -and $path.EndsWith('.msi')) -or ($script:fault -eq 'exe' -and $path.EndsWith('-setup.exe'))) {throw 'fixture signing failure'}
            [IO.File]::AppendAllText($path,'-signed')
            if($script:fault -eq 'foreign'){Text (Join-Path ([IO.Path]::GetDirectoryName($path)) 'wintun.dll') 'changed-third-party'}
            if($script:fault -eq 'added_file'){Text (Join-Path ([IO.Path]::GetDirectoryName($path)) 'unexpected.dll') 'unexpected-file'}
        }
        Manifest = { param($payload)
            $script:events.Add('manifest'); Check ([IO.File]::ReadAllText((Join-Path $payload 'app/Tarvis.App.dll')).EndsWith('-signed'))
            Assert-TarvisSidecar (Join-Path $payload 'service/tarvis-client.exe')
            Text (Join-Path $payload 'payload-manifest.json') 'signed-manifest'
        }
        Package = { param($payload,$directory)
            $script:events.Add('package'); Check ([IO.File]::ReadAllText((Join-Path $payload 'payload-manifest.json')) -eq 'signed-manifest')
            if($script:fault -eq 'package'){throw 'fixture packaging failure'}
            New-Item -ItemType Directory -Path $directory | Out-Null
            $path=Join-Path $directory 'TARVIS-20.0.4-x64-beta.4.msi'; Text $path 'msi'; return $path
        }
        Setup = { param($msi,$directory)
            $script:events.Add('setup'); Check ([IO.File]::ReadAllText($msi).EndsWith('-signed')); Assert-TarvisSidecar $msi
            if($script:fault -eq 'setup'){throw 'fixture setup failure'}
            New-Item -ItemType Directory -Path $directory | Out-Null
            $path=Join-Path $directory 'TARVIS-20.0.4-x64-beta.4-setup.exe'; Text $path ('embedded:'+([IO.File]::ReadAllText($msi))); return $path
        }
        Verify = { param($payload,$msi,$setup)
            $script:events.Add('verify'); Check ([IO.File]::ReadAllText($setup) -eq 'embedded:msi-signed-signed')
            if($script:fault -eq 'verify'){throw 'fixture trust failure'}
            if($script:fault -eq 'late_tamper'){Text (Join-Path $payload 'service/wintun.dll') 'changed-after-packaging'}
            if($script:fault -eq 'stale_hash'){Text ($setup+'.sha256') ('0'*64)}
        }
        Provenance = { param($destination)
            if ($script:fault -eq 'provenance') { throw 'source changed' }
            Text (Join-Path $destination 'build-source.json') '{"format":1,"publication_ready":false}'
        }
    }
}
function Publish([string]$path,[string]$failure='') {
    $fixture=Fixture $path; $script:events=[Collections.Generic.List[string]]::new(); $script:fault=$failure
    try { Invoke-TarvisReleaseSequence $fixture.Payload $fixture.Output '20.0.4' 'beta.4' ('a'*64) (Steps) -ReleaseDate '09.11.2026' }
    finally { Close-TarvisArtifactOutput $fixture.Output }
}
try {
    $published=Join-Path $root 'release'
    Publish $published
    $final=Join-Path $published 'TARVIS-20.0.4-x64-beta.4-setup.exe'
    Check ([IO.File]::ReadAllText($final) -eq 'embedded:msi-signed-signed')
    Assert-TarvisSidecar $final
    Check (-not (Test-Path (Join-Path $published 'work')))
    Check ($events.IndexOf('manifest') -lt $events.IndexOf('package'))
    Check ($events.IndexOf('sign:TARVIS-20.0.4-x64-beta.4.msi') -lt $events.IndexOf('setup'))
    Check ($events.IndexOf('sign:TARVIS-20.0.4-x64-beta.4-setup.exe') -lt $events.IndexOf('verify'))
    Check (-not ($events -contains 'sign:wintun.dll')); Check (-not ($events -contains 'sign:Microsoft.UI.Xaml.dll'))
    $manifest=Get-Content (Join-Path $published 'release-manifest.json') -Raw | ConvertFrom-Json
    Check ($manifest.version -eq '20.0.4-beta.4'); Check ($manifest.publisher_sha256 -eq ('a'*64))
    Check ($manifest.publication_ready -eq $false); Check ($manifest.purpose -eq 'release-candidate')
    Check ($manifest.build_source_sha256 -eq (Get-FileHash (Join-Path $published 'build-source.json') -Algorithm SHA256).Hash)
    Check (@($manifest.assets.PSObject.Properties).Count -eq 2)
    Check ($manifest.format -eq 3); Check ($manifest.release_mode -eq 'authenticode'); Check ($manifest.authenticode -eq $true)
    $before=(Get-FileHash $final).Hash
    foreach ($failure in @('input','sign','foreign','added_file','package','msi','setup','exe','verify','late_tamper','stale_hash','provenance')) {
        MustFail { Publish $published $failure }
        Check ((Get-FileHash $final).Hash -eq $before)
        Check (@(Get-ChildItem $root -Directory -Filter 'release.staging-*').Count -eq 0)
        if($failure -eq 'input'){Check (-not (@($events | Where-Object { $_.StartsWith('sign:') }).Count))}
    }
    Publish $published; Publish $published
    Check (Test-Path ($published+'.previous')); Check (-not (Test-Path ($published+'.previous.previous')))
    $fixture=Fixture (Join-Path $root 'wrong-path')
    try {
        $script:fault='';$bad=Steps
        $bad.Package={param($payload,$directory) $path=Join-Path $root 'foreign.msi';Text $path 'do-not-sign';return $path}
        MustFail { Invoke-TarvisReleaseSequence $fixture.Payload $fixture.Output '20.0.4' 'beta.4' ('a'*64) $bad -ReleaseDate '09.11.2026' }
        Check ([IO.File]::ReadAllText((Join-Path $root 'foreign.msi')) -eq 'do-not-sign')
        MustFail { Invoke-TarvisReleaseSequence $fixture.Payload $fixture.Output '20.0.4' 'development' ('a'*64) (Steps) -ReleaseDate '09.11.2026' }
    } finally { Close-TarvisArtifactOutput $fixture.Output }
    $arguments=@(Get-TarvisSignArguments ('b'*40) 'https://timestamp.example.org' 'CurrentUser')
    Check ('/sha1' -in $arguments); Check ('/sm' -notin $arguments); Check ('/p' -notin $arguments); Check ('/a' -notin $arguments)
    Check ('/sm' -in @(Get-TarvisSignArguments ('b'*40) 'https://timestamp.example.org' 'LocalMachine'))
    MustFail {Get-TarvisSignArguments ('b'*40) 'http://timestamp.example.org' 'CurrentUser'}
    MustFail {Get-TarvisSignArguments ('b'*40) 'https://user:secret@timestamp.example.org' 'CurrentUser'}
    MustFail {Get-TarvisSignArguments '/a' 'https://timestamp.example.org' 'CurrentUser'}
    $rsa=[Security.Cryptography.RSA]::Create(2048)
    try {
        $request=[Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=WDTT isolated fixture',$rsa,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $oids=[Security.Cryptography.OidCollection]::new();[void]$oids.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($oids,$true))
        $certificate=$request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-1),[DateTimeOffset]::UtcNow.AddDays(1))
        try {
            $sha=Get-TarvisCertificateSha256 $certificate
            Assert-TarvisSigningCertificate $certificate $certificate.Thumbprint $sha; Check $true
            MustFail {Assert-TarvisSigningCertificate $certificate $certificate.Thumbprint ('0'*64)}
            MustFail {Assert-TarvisSigningCertificate $certificate ('0'*40) $sha}
            $publicOnly=[Security.Cryptography.X509Certificates.X509Certificate2]::new($certificate.RawData)
            try {MustFail {Assert-TarvisSigningCertificate $publicOnly $publicOnly.Thumbprint $sha}}finally{$publicOnly.Dispose()}
            $script:signature=[pscustomobject]@{Status='Valid';SignerCertificate=$certificate;TimeStamperCertificate=$certificate}
            function Get-AuthenticodeSignature {param([string]$LiteralPath) return $script:signature}
            Assert-TarvisPublisherSignature 'fixture' $certificate.Thumbprint $sha $true; Check $true
            $script:signature.TimeStamperCertificate=$null
            MustFail {Assert-TarvisPublisherSignature 'fixture' $certificate.Thumbprint $sha $true}
            $script:signature.Status='HashMismatch'
            MustFail {Assert-TarvisPublisherSignature 'fixture' $certificate.Thumbprint $sha $false}
        } finally {$certificate.Dispose()}
    } finally {$rsa.Dispose()}
    $fixture=Fixture (Join-Path $root 'unsigned')
    try {
        $script:fault=''; $script:events=[Collections.Generic.List[string]]::new(); $unsigned=Steps
        $unsigned.Sign={ throw 'Unsigned-beta called Authenticode signing' }
        $unsigned.Manifest={param($payload) Text (Join-Path $payload 'payload-manifest.json') 'unsigned-manifest'}
        $unsigned.Package={param($payload,$directory) New-Item -ItemType Directory -Path $directory | Out-Null; $path=Join-Path $directory 'TARVIS-20.0.4-x64-beta.4.msi';Text $path 'msi';return $path}
        $unsigned.Setup={param($msi,$directory) Assert-TarvisSidecar $msi;New-Item -ItemType Directory -Path $directory | Out-Null;$path=Join-Path $directory 'TARVIS-20.0.4-x64-beta.4-setup.exe';Text $path ('embedded:'+([IO.File]::ReadAllText($msi)));return $path}
        $unsigned.Verify={param($payload,$msi,$setup) Check ([IO.File]::ReadAllText($setup) -eq 'embedded:msi')}
        MustFail {Invoke-TarvisReleaseSequence $fixture.Payload $fixture.Output '20.0.4' '' '' $unsigned 'unsigned-beta' -ReleaseDate '09.11.2026'}
        MustFail {Invoke-TarvisReleaseSequence $fixture.Payload $fixture.Output '20.0.4' 'beta.4' ('a'*64) $unsigned 'unsigned-beta' -ReleaseDate '09.11.2026'}
        Invoke-TarvisReleaseSequence $fixture.Payload $fixture.Output '20.0.4' 'beta.4' '' $unsigned 'unsigned-beta' -ReleaseDate '09.11.2026'
        $record=Get-Content (Join-Path $root 'unsigned/release-manifest.json') -Raw | ConvertFrom-Json
        Check ($record.release_mode -eq 'unsigned-beta');Check ($record.authenticode -eq $false);Check ($record.publisher_sha256 -eq '')
        Check (-not (Test-Path (Join-Path $root 'unsigned/windows-update.json')))
    } finally {Close-TarvisArtifactOutput $fixture.Output}
    $fixture=Fixture (Join-Path $root 'unsigned-stable')
    try {
        $stable=$unsigned.Clone()
        $stable.Package={param($payload,$directory) New-Item -ItemType Directory -Path $directory | Out-Null;$path=Join-Path $directory 'TARVIS-21.0.0-x64.msi';Text $path 'msi';return $path}
        $stable.Setup={param($msi,$directory) Assert-TarvisSidecar $msi;New-Item -ItemType Directory -Path $directory | Out-Null;$path=Join-Path $directory 'TARVIS-21.0.0-x64-setup.exe';Text $path ('embedded:'+([IO.File]::ReadAllText($msi)));return $path}
        MustFail {Invoke-TarvisReleaseSequence $fixture.Payload $fixture.Output '21.0.0' 'beta.1' '' $stable 'unsigned-stable' -ReleaseDate '09.11.2026'}
        MustFail {Invoke-TarvisReleaseSequence $fixture.Payload $fixture.Output '21.0.0' '' ('a'*64) $stable 'unsigned-stable' -ReleaseDate '09.11.2026'}
        MustFail {Invoke-TarvisReleaseSequence $fixture.Payload $fixture.Output '21.0.0' '' '' $stable 'unsigned-stable' -ReleaseDate '31.11.2026'}
        Invoke-TarvisReleaseSequence $fixture.Payload $fixture.Output '21.0.0' '' '' $stable 'unsigned-stable' -ReleaseDate '09.11.2026'
        $record=Get-Content (Join-Path $root 'unsigned-stable/release-manifest.json') -Raw | ConvertFrom-Json
        Check ($record.version -eq '21.0.0');Check ($record.release_date -eq '09.11.2026')
        Check ($record.release_mode -eq 'unsigned-stable');Check ($record.authenticode -eq $false);Check ($record.publication_ready -eq $false)
        Check (@($record.assets.PSObject.Properties).Count -eq 2)
    } finally {Close-TarvisArtifactOutput $fixture.Output}
    Initialize-TarvisAssemblyMetadataReader
    MustFail {[TarvisReleaseMetadata]::Read((Join-Path $published 'payload-manifest.json'),'UpdatePublisherSha256')}
    if($MetadataFixtureDirectory) {
        $env:TARVIS_METADATA_EXECUTION_MARKER=Join-Path $root 'must-not-execute'
        Check ([TarvisReleaseMetadata]::Read((Join-Path $MetadataFixtureDirectory 'single/metadata.dll'),'UpdatePublisherSha256') -eq ('a'*64))
        MustFail {[TarvisReleaseMetadata]::Read((Join-Path $MetadataFixtureDirectory 'duplicate/metadata.dll'),'UpdatePublisherSha256')}
        MustFail {[TarvisReleaseMetadata]::Read((Join-Path $MetadataFixtureDirectory 'single/metadata.dll'),'missing-key')}
        Check (-not (Test-Path $env:TARVIS_METADATA_EXECUTION_MARKER))
        Remove-Item Env:TARVIS_METADATA_EXECUTION_MARKER
    }
    Write-Output "Release sequence checks passed: $checks"
} finally {
    Assert-TarvisArtifactTree $root; Remove-Item -LiteralPath $root -Recurse -Force
}
