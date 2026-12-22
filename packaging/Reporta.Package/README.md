# Reporta MSIX packaging scaffold

This folder adds a separate MSIX packaging path for the existing Reporta Windows application. It does not change the existing MSI installer or its build scripts.

## What the package contains

- `Porta.ControlCenter.exe` — the app launched from the Start menu.
- `ari.exe` — the per-user agent runtime started by the packaged Control Center.
- `Porta.UserAgent.exe` — started and managed by the Store-mode agent runtime.
- Package identity detection selects the existing Store-mode per-user data path.

The manifest also declares the existing `porta:` protocol and the `runFullTrust` capability required for a packaged full-trust desktop application.

## Build a structural test package

Run from the repository root in Windows PowerShell:

```powershell
.\packaging\Reporta.Package\build-msix.ps1 -PackageIdentityName "IDENTITY_FROM_PARTNER_CENTER" -Publisher "PUBLISHER_FROM_PARTNER_CENTER"
```

The script:
1. Publishes all three existing .NET projects as self-contained, single-file x64 executables using the same publish settings as the existing release build.
2. Generates the required package image sizes from the existing app icon.
3. Applies the supplied package identity and publisher to the manifest.
4. Creates and validates `artifacts\msix\Reporta_x64.msix` using the free Windows SDK `MakeAppx.exe`.

The package identity and publisher parameters are deliberately required. They must be copied exactly from the existing Reporta reservation in Partner Center; the display name `Reporta` is not a substitute for the package identity.

The `.msixupload` container is structurally suitable for the Partner Center upload workflow, but the current CI build deliberately uses a **temporary test identity**. It must not be submitted. The final package must use the exact reserved identity and publisher from Partner Center and pass Store-mode runtime testing. The package is unsigned; Microsoft Store signing is handled after submission. The optional `.appxsym` symbols file is omitted, so Partner Center crash-symbol analysis will not be available for this build.

## Important

- Do not edit or replace the MSI installer.
- Do not use a guessed identity or publisher.
- Do not submit this scaffold to Partner Center until the final Store package has been signed/validated and the Store-mode behavior has been tested.
