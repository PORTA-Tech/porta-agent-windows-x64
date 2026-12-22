# Reporta MSIX packaging

This is a separate MSIX packaging path for the existing Reporta Windows application. It does not change the existing MSI installer or its build scripts.

## Package contents

- `Porta.ControlCenter.exe` — the Start menu app.
- `ari.exe` — the per-user agent runtime.
- `Porta.UserAgent.exe` — the user-session activity/input process.
- Store-mode per-user data path, declared `porta:` protocol, and `runFullTrust` capability.

## Reserved Microsoft Store identity

These values were copied from the existing Reporta product in Partner Center → Product management → Product Identity. Keep them exact:

- `Package/Identity/Name`: `Reporta.Reporta`
- `Package/Identity/Publisher`: `CN=F2594DA6-8542-4CAA-8E18-054DF5C45A69`
- `Package/Properties/PublisherDisplayName`: `Reporta`

The Store ID is `9P8MPLKZ1SSP`. Do not substitute the display name for the package identity.

## Build the production-identity package

The repository workflow `.github/workflows/reporta-msix-store-package.yml` builds the package with the reserved identity. Run it manually from the `msix-store-compatibility` branch using GitHub Actions → Reporta MSIX Store Package → Run workflow. It publishes the `.msixupload` as a downloadable workflow artifact.

To build locally from the repository root in Windows PowerShell:

```powershell
.\packaging\Reporta.Package\build-msix.ps1 -PackageIdentityName "Reporta.Reporta" -Publisher "CN=F2594DA6-8542-4CAA-8E18-054DF5C45A69" -PublisherDisplayName "Reporta"
```

The script publishes the three existing .NET projects as self-contained x64 executables, creates the package assets from the existing app icon, and creates:

- `artifacts\msix\Reporta_x64.msix`
- `artifacts\msix\Reporta_x64.msixupload`

The package is unsigned. Microsoft Store signing occurs through the Store submission process; no paid signing certificate is required for this path.

## Structural test workflow

`.github/workflows/msix-package-check.yml` deliberately continues to use a temporary test identity. Its artifact is for CI structural testing only and must never be submitted to Partner Center.

## Guardrails and remaining verification

- Do not edit or replace the existing MSI installer.
- Do not submit the temporary-identity CI artifact.
- A successful package build does not prove Store runtime readiness. Install and exercise the production-identity package on a real Windows user session, then run the Windows App Certification Kit and complete Partner Center submission checks.
- The optional `.appxsym` symbols file is currently omitted.
