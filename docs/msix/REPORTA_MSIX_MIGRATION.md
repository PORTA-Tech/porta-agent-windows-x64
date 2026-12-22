# Reporta MSIX Store Compatibility

## Scope

Prepare the existing Windows product in this repository for Microsoft Store distribution as an MSIX package. This is a migration of the existing product, not a rewrite and not a new repository. The current MSI remains unchanged while the Store package is developed on the `msix-store-compatibility` branch.

## Current architecture confirmed in source

- `Porta.ControlCenter`: WPF desktop application and the user-facing project/task/report workflow.
- `Porta.UserAgent`: per-user desktop process for input/activity signals and user prompts.
- `Porta.Agent.Service` (output executable `ari.exe`): hosts the local Kestrel API and the background workers that persist activity, generate reports, and communicate with the control plane.
- The current MSI installs the service machine-wide, writes an HKLM Run entry, registers the `porta:` protocol through registry keys, and installs under Program Files.
- Core database, local API settings, endpoint metadata, and several secrets currently resolve under CommonApplicationData / ProgramData.
- Secrets currently use DPAPI LocalMachine scope.
- The service launches the user-session process through a Windows-session watchdog.
- The service registers workers for Defender exclusions, MSI-based self-updates, shared-folder ACL repair, and database backups.
- Control Center's current update flow downloads and launches an elevated PowerShell/MSI installer.

## Store blockers to resolve

1. **Windows service dependency** — a normal Store package must not depend on an unrestricted LocalSystem service. The existing service-hosted engine and local API need to run as a normal per-user background process, or use another Store-approved background execution model.
2. **Cross-session process launch** — remove the service watchdog's CreateProcessAsUser/WTS dependency from the Store runtime. The package should start the user agent in the signed-in user's session.
3. **Machine-wide data paths and ACLs** — move runtime database, settings, logs, and writable state to per-user package/local application data. Define a safe migration/import path for existing ProgramData data.
4. **Machine-scoped secrets** — move Store-runtime secrets to CurrentUser DPAPI and preserve the existing authentication/linking behavior. Do not silently discard or regenerate existing device identity.
5. **Privileged maintenance workers** — do not run Defender exclusion commands, machine ACL repair, or MSI self-update from the Store package.
6. **Startup and protocol registration** — replace HKLM Run and manual registry protocol registration with package manifest declarations and user-consented startup behavior.
7. **Update UX** — Store builds must not invoke elevated MSI/PowerShell updates. Updates should be delivered by Microsoft Store.
8. **Package identity and signing** — populate the package identity/publisher from the existing Partner Center reservation before producing a Store-uploadable package. Do not invent the publisher subject.

## Migration approach

### Phase A — establish a separate Store packaging path
- Keep the existing MSI and its release path intact.
- Add an MSIX packaging project and manifest for the existing desktop UI.
- Use package identity supplied by Partner Center.
- Make the package architecture x64 and ensure the package includes all required runtime binaries and assets.

### Phase B — introduce a per-user runtime mode
- Rehost the existing service composition as a normal user process for Store builds.
- Keep the local API loopback-only and token-protected.
- Replace the service watchdog with a user-session launch/lifecycle mechanism.
- Add a per-user data-path abstraction and migration logic.
- Add CurrentUser-scoped secret storage with explicit migration behavior.
- Exclude privileged maintenance and MSI update workers from Store mode.

### Phase C — Store-specific app behavior
- Use package manifest protocol activation for `porta:` if supported by the reserved package identity.
- Use the StartupTask API/manifest only where the user can enable it and where Store policy permits.
- Hide or replace MSI-only update UI in Store builds.
- Ensure uninstall does not delete user-owned reports or data unexpectedly.

### Phase D — verification
- Build the existing solution and Store package on Windows.
- Run existing test suites plus Store-mode tests.
- Verify first launch, sign-in/device linking, local API authentication, activity capture, project/task context, report generation and send, restart/startup behavior, upgrade, and uninstall.
- Validate the generated package with the Windows App Certification Kit and submit through the already-reserved Reporta product.

## Guardrails

- No paid certificate, paid build service, paid hosting, or new repository is required for this work.
- Do not modify the existing MSI behavior as part of Store migration.
- Do not remove or reset current device credentials as a shortcut around DPAPI migration.
- Do not claim Store readiness until the package builds and Store-mode end-to-end behavior is verified.
- The reserved Partner Center identity is confirmed: Name `Reporta.Reporta`; Publisher `CN=F2594DA6-8542-4CAA-8E18-054DF5C45A69`; PublisherDisplayName `Reporta`.

## Verified implementation status (2026-12-22)

### Phase A — separate Store packaging path

**Technical packaging scaffold: complete.** Verified on GitHub Actions:

- The existing solution builds on a Windows runner.
- The Store package script publishes the x64 app payload and creates an unsigned MSIX.
- The script wraps the MSIX in a Partner Center `.msixupload` archive and validates that the archive contains the package.
- The standalone package workflow completed successfully (run 51002598194); the uploaded artifact is `reporta-msix-unsigned-structural-test`.
- The package-check workflow also completed successfully (run 51002581878).
- The branch comparison against `main` shows no changes under `installer/`; the existing MSI installer files remain untouched.

**Production identity confirmed and wired into the manual package workflow:** Name `Reporta.Reporta`; Publisher `CN=F2594DA6-8542-4CAA-8E18-054DF5C45A69`; PublisherDisplayName `Reporta`. The manifest remains a template and is populated by the build script. The normal CI structural-test workflow still uses a temporary identity and its artifact must never be submitted. The production-identity workflow creates the candidate `.msixupload` artifact.

### Phase B — implementation progress

The Store runtime branch now includes the following implementation work:

- The packaged app starts the agent as a normal user process; Store mode does not register the Windows service.
- Packaged startup checks for the existing MSI installation and blocks Store startup until that installation is removed, preventing two agents from tracking and sending reports at the same time.
- Packaged startup preserves a user/machine-configured backend URL and otherwise applies the same HTTPS control-plane default as the existing MSI installer.
- Store worker composition excludes the cross-session user-agent watchdog, Defender exclusion worker, and MSI updater. The existing MSI composition remains available.
- The Store data root is per-user. Legacy files from the MSI ProgramData root and the previous per-user LocalAppData root are copied into it without moving or deleting the originals.
- The core SQLite database is migrated with SQLite's online backup API and checked with `PRAGMA integrity_check`; this avoids a plain file copy that could miss committed WAL data.
- Legacy LocalMachine DPAPI secrets can be read for migration and are rewritten with CurrentUser protection only after successful decryption.
- Report-send/digest state, focus labels, app-category overlays, local API state, logs, and other runtime files now resolve through the shared data-path policy.
- Database backups use the Store user's data folder and do not apply the MSI service's machine-wide ACL policy.
- Regression tests cover per-user file migration, SQLite migration, DPAPI scope fallback, backup location, and Store-versus-MSI worker composition.

**Still required before Phase B can be called complete:** the latest Windows validation run must pass; then the packaged app must be installed and exercised on a real Windows user session to verify first launch, device linking, activity capture, report sending, restart/upgrade, and uninstall behavior. The CI package-layout test is not a substitute for those runtime checks.

Phase B runtime migration and end-to-end Store behavior verification remain in progress. A successful package-layout build alone does not establish Store certification or functional readiness.


### Production identity package workflow

A manual GitHub Actions workflow, `.github/workflows/reporta-msix-store-package.yml`, now builds the package using the exact identity from Partner Center and uploads the resulting `.msixupload` as an artifact. This creates a production-identity package candidate; it does not sign, submit, certify, or establish end-to-end Store readiness. Real Windows user-session testing and Windows App Certification Kit validation remain required.
