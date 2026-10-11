# Temporary Windows companion installer

Use PowerShell 7.4 or later (`pwsh`), x64 Windows and the enrolled user's
account. Stage 09 downloads contain a standalone `install.ps1` with its
lifecycle helper embedded; a source checkout uses `WindowsLifecycle.ps1`
beside the installer. Native installation remains a Stage 10 prerequisite.
Only use Windows packages built and validated on Windows.

For a Development server, download `install.ps1` and
`release-public-key.pem` from the dashboard first. Then run:

```powershell
pwsh -File .\install.ps1 -Origin http://<LAN-host>:5173/api/development/downloads -AllowDevelopment -PublicKeyPath .\release-public-key.pem -AllowHttp -Server http://<LAN-host>:5173
```

Approve the code in the dashboard. No owner password or device credential is
included in these downloads or URLs. The external key and development manifest
require `-AllowDevelopment`; HTTP also requires `-AllowHttp`. Production uses
HTTPS and the embedded production verification key. RSA-PSS signatures and
archive hashes are checked for both flows. HTTP pairing and subsequent
credential requests require the server bootstrap to report Development mode.

`-InstallRoot` and `-DataRoot` select isolated roots for disposable tests. The
installer prints the complete pairing command with config and data roots.
Repeat installs retain enrollment, settings, skill content and pending edits.
`-Operation Stop` stops owned background and tray tasks while retaining their
registration. `-Operation Repair` repairs owned lifecycle tasks. `-Operation Uninstall`
stops/removes verified owned binaries and tasks while preserving config and
data; changed or unmanaged content is retained. Device revocation is separate
and must be performed in the dashboard. Task Scheduler logout behavior and
native tray notifications need validation on a real Windows host.
