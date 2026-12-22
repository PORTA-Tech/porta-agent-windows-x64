# Reporta Store-mode data and process inventory

This inventory is based on the current `main` source tree as inspected for the `msix-store-compatibility` branch. It is a migration checklist, not a statement that Store mode is implemented.

## Process model

| Existing component | Current responsibility | Store-mode requirement |
|---|---|---|
| `ari.exe` / `Porta.Agent.Service` | Hosts local Kestrel API and core/reporting/background workers | Run as a normal per-user background process; no SCM service registration |
| `Porta.UserAgent.exe` | User-session capture signals, prompts, widgets | Start and stop in the user's own session; no service-launched cross-session process |
| `Porta.ControlCenter.exe` | WPF user interface, project/task/report workflows | Package as the primary app entry point |

## Known machine-wide storage dependencies

| Area | Current location/mechanism | Migration concern |
|---|---|---|
| Core SQLite database | `%ProgramData%\PortaAgent\core-state.db` via `DbPaths` | Must move to per-user writable app data and preserve/migrate existing DB |
| Local API runtime settings | `%ProgramData%\PortaAgent\security\local-api.runtime.json` | Per-user path; token is sourced from `Secrets` |
| Local API endpoint metadata | `%ProgramData%\PortaAgent\local-api.endpoint.json` | Per-user path; preserve loopback-only binding |
| Install/API/device secrets | `%ProgramData%\PORTA\secrets` | DPAPI currently uses LocalMachine scope; Store mode needs CurrentUser storage and safe credential migration |
| User-agent and service logs | Multiple paths use CommonApplicationData / ProgramData | Per-user logs; ensure log readers and diagnostics use the same path |
| User-agent shared metadata | Focus labels, app category overlays, session context, and related JSON files in ProgramData | Replace shared cross-process files with per-user app data and retain atomic writes |
| Reporter/digest state | Service worker state files in ProgramData | Per-user path, same idempotency and retry guarantees |
| Database backups | ProgramData backup folder | Per-user path and explicit retention policy |

## Privileged or machine-wide behavior

- `AddWindowsService` configures the current host for SCM operation.
- `CurrentSessionUserAgentWatchdog` uses Windows session APIs to start/monitor the user agent.
- `SharedDataAclHealer` changes ACLs on the shared ProgramData folder.
- `DefenderExclusionWorker` runs PowerShell to add a Defender exclusion.
- `AgentUpdateWorker` and Control Center update UI support MSI installation and elevated PowerShell.
- WiX `Product.wxs` installs per-machine, registers a Windows service, writes HKLM Run, writes machine environment state, and registers `porta:` using registry entries.

These behaviors must not run in the Store package. Keep them available only to the existing MSI channel if the product continues to support it.

## Important implementation constraint

The database, secrets, identity link, local API token, port selection, report-send state, and cross-process metadata form one coupled persistence contract. Do not change only `DbPaths` or only the secret directory. A Store-mode migration must update every reader/writer to one shared per-user path policy and must include tests proving:
- all packaged processes resolve the same per-user data root;
- the local API remains bound to loopback and authenticated;
- existing report/project/task data is migrated without loss;
- device linking and report sending still work after migration;
- secrets cannot be read by another Windows user;
- reinstall/upgrade does not reset identity or duplicate sends.

## Next implementation sequence

1. Introduce one shared per-user data-root abstraction with test overrides.
2. Route database, local API settings/endpoint, identity, logs, metadata, reporter state and backup paths through it.
3. Add CurrentUser DPAPI handling with an explicit one-time migration path; never overwrite or discard existing secrets on migration failure.
4. Add a Store-mode user-process host and replace cross-session process launching.
5. Condition privileged workers and MSI updater out of Store mode.
6. Add the MSIX package project and manifest after copying the exact Package Identity Name and Publisher from the reserved Reporta Partner Center product.
