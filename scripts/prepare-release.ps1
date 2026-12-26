$ErrorActionPreference = 'Stop'
if ($env:PRODUCTION -eq 'true') {
  if ($env:GITHUB_REPOSITORY -cne 'Wiktor102/skillhold') { throw 'Unexpected production repository.' }
  $version = (Get-Content VERSION -Raw).Trim()
  if ($env:GITHUB_REF -cne ('refs/tags/v' + $version)) { throw 'Production signing requires the exact release tag.' }
  python scripts/publish-release.py --check $version
  if ($LASTEXITCODE -ne 0) { throw 'Release version already exists or remote inventory cannot be checked.' }
}
$trust = Join-Path $env:RUNNER_TEMP ('skillhold-trust-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $trust | Out-Null
$privatePath = Join-Path $trust 'private.pem'
$publicPath = Join-Path $trust 'public.pem'
$imported = @()
$certificate = $null
$temporaryTrust = $null
try {
  $extra = @()
  if ($env:PRODUCTION -eq 'true') {
    if ([string]::IsNullOrWhiteSpace($env:SIGNING_KEY) -or [string]::IsNullOrWhiteSpace($env:VERIFY_KEY)) {
      throw 'Configure the protected production signing secret and public key variable.'
    }
    if ([string]::IsNullOrWhiteSpace($env:WINDOWS_PFX_BASE64) -or [string]::IsNullOrWhiteSpace($env:WINDOWS_PFX_PASSWORD) -or [string]::IsNullOrWhiteSpace($env:WINDOWS_PUBLISHER) -or [string]::IsNullOrWhiteSpace($env:WINDOWS_RELEASE_ORIGIN)) {
      throw 'Configure the protected Windows PFX/password secrets and publisher/HTTPS release-origin variables.'
    }
    $pfxPath = Join-Path $trust 'signing.pfx'
    try {
      [IO.File]::WriteAllBytes($pfxPath, [Convert]::FromBase64String($env:WINDOWS_PFX_BASE64))
      $password = ConvertTo-SecureString $env:WINDOWS_PFX_PASSWORD -AsPlainText -Force
      $imported = @(Import-PfxCertificate -FilePath $pfxPath -Password $password -CertStoreLocation Cert:\CurrentUser\My -ErrorAction Stop)
      $signers = @($imported | Where-Object HasPrivateKey)
      if ($signers.Count -ne 1) { throw 'Provide exactly one Windows signing certificate with its private key.' }
      $certificate = $signers[0]
    } catch {
      throw 'Production Windows signing certificate import failed.'
    } finally {
      Remove-Item -LiteralPath $pfxPath -Force -ErrorAction SilentlyContinue
    }
    if ($certificate.Subject -cne $env:WINDOWS_PUBLISHER -or $certificate.Subject -match 'Development') {
      throw 'Production Windows publisher must exactly match the external certificate and cannot be Development.'
    }
    $publisher = $env:WINDOWS_PUBLISHER
    if ($env:WINDOWS_RELEASE_ORIGIN -cne 'https://github.com/Wiktor102/skillhold/releases/download') { throw 'Unexpected production release origin.' }
    $pin = $env:WINDOWS_CERT_SHA256
    $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($certificate.RawData))
    if ($pin -notmatch '^[A-Fa-f0-9]{64}$' -or $actual -cne $pin.ToUpperInvariant()) { throw 'Windows certificate SHA256 pin mismatch.' }
    # Trust only the pinned leaf, temporarily, on this disposable hosted runner.
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Production signing requires a disposable GitHub-hosted runner.' }
    $cer = Join-Path $trust 'public.cer'
    Export-Certificate -Cert $certificate -FilePath $cer | Out-Null
    $temporaryTrust = Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
    $extra = @('--windows-release-origin', $env:WINDOWS_RELEASE_ORIGIN)
    [IO.File]::WriteAllText($privatePath, $env:SIGNING_KEY)
    [IO.File]::WriteAllText($publicPath, $env:VERIFY_KEY)
  } else {
    $rsa = [Security.Cryptography.RSA]::Create(3072)
    try {
      [IO.File]::WriteAllText($privatePath, $rsa.ExportPkcs8PrivateKeyPem())
      [IO.File]::WriteAllText($publicPath, $rsa.ExportSubjectPublicKeyInfoPem())
    } finally { $rsa.Dispose() }
    $sequence = 0
    if (-not [int]::TryParse($env:WINDOWS_DEVELOPMENT_SEQUENCE, [ref]$sequence) -or $sequence -lt 1 -or $sequence -gt 9999) {
      throw 'Fixture Windows development sequence must be an integer in 1..9999.'
    }
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
      throw 'Fixture certificate verification requires an elevated disposable Windows runner.'
    }
    $publisher = 'CN=Skillhold Development Release Fixture'
    $certificate = New-SelfSignedCertificate -Type Custom -Subject $publisher -KeyUsage DigitalSignature -CertStoreLocation Cert:\CurrentUser\My -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3','2.5.29.19={text}')
    $cer = Join-Path $trust 'public.cer'
    Export-Certificate -Cert $certificate -FilePath $cer | Out-Null
    $temporaryTrust = Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
    $extra = @('--development', '--windows-development-sequence', $sequence)
    $core = (Get-Content VERSION -Raw).Trim().Split('-')[0]
    $extra += @('--version', "${core}-dev.$($env:GITHUB_SHA.Substring(0, 12))")
  }
  # Builds receive paths/store references only, never raw signing secrets.
  foreach ($name in @('SIGNING_KEY', 'WINDOWS_PFX_BASE64', 'WINDOWS_PFX_PASSWORD', 'GH_TOKEN')) {
    [Environment]::SetEnvironmentVariable($name, $null, 'Process')
  }
  python scripts/package-release.py --platform windows --platform linux --output "$env:RUNNER_TEMP/skillhold-prepared" --public-key $publicPath --private-key $privatePath --windows-publisher $publisher --windows-certificate-thumbprint $certificate.Thumbprint @extra
  if ($LASTEXITCODE -ne 0) { throw 'Package preparation failed.' }
  Export-Certificate -Cert $certificate -FilePath "$env:RUNNER_TEMP/skillhold-prepared/Skillhold.cer" | Out-Null
  if ($env:PRODUCTION -eq 'true') {
    python scripts/verify-release.py "$env:RUNNER_TEMP/skillhold-prepared" $env:GITHUB_SHA
    if ($LASTEXITCODE -ne 0) { throw 'Release verification failed.' }
  }
} finally {
  if ($temporaryTrust) { Remove-Item -LiteralPath ('Cert:\LocalMachine\TrustedPeople\' + $temporaryTrust.Thumbprint) -Force -ErrorAction SilentlyContinue }
  foreach ($item in $imported) { Remove-Item -LiteralPath ('Cert:\CurrentUser\My\' + $item.Thumbprint) -DeleteKey -Force -ErrorAction SilentlyContinue }
  if ($certificate -and $imported.Count -eq 0) { Remove-Item -LiteralPath ('Cert:\CurrentUser\My\' + $certificate.Thumbprint) -DeleteKey -Force -ErrorAction SilentlyContinue }
  Remove-Item -LiteralPath $trust -Recurse -Force
}
