# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project

Windows port of KuraTako, a local multi-engine database manager (MySQL, MariaDB, PostgreSQL, Redis, Valkey, MongoDB, Memcached) that runs databases as plain child processes: no Docker, no admin rights. The macOS original (Swift/SwiftUI) lives in a separate repo (`Nero03026/KuraTako`, usually checked out at `../KuraTako`) and is the reference for behavior. Port its design, not its quirks: the macOS code still uses the codename "DBDock" for paths and log prefixes; this repo uses "KuraTako" everywhere.

`SPEC.md` records only where Windows differs from macOS (Scoop instead of Homebrew, no SIGTERM, no native Redis, etc.) and tracks what is implemented (✅/🔲/❓). Update it when a decision is made or a 🔲 item lands. UI text and docs are Traditional Chinese (Taiwan terminology).

## Commands

```bash
dotnet test --project tests/KuraTako.Core.Tests                     # all tests (works on macOS/Linux too)
dotnet test --project tests/KuraTako.Core.Tests --filter-method "*RejectsUnsafeVersions*"   # single test
dotnet build src/KuraTako.App -p:Platform=x64 -r win-x64            # Windows only
dotnet run --project src/KuraTako.App -p:Platform=x64 -r win-x64    # Windows only
dotnet build installer -c Release -p:Platform=x64                    # Windows only: publishes the App, then builds artifacts/installer/*-setup.exe
powershell -ExecutionPolicy Bypass -File installer/Publish-Release.ps1 -DryRun   # Windows only: release build into artifacts/release, publishes nothing
```

- Tests run on Microsoft.Testing.Platform (opted in via `global.json`), so use `dotnet test --project …`, not the old VSTest syntax.
- `KuraTako.App` cannot build on macOS/Linux: the WinUI XAML compiler is Windows-only, so `dotnet build` of the whole `.slnx` fails off Windows. Build `KuraTako.Core` and the tests individually there. There is no CI (no GitHub Actions, by the owner's choice), so build the App on Windows before merging.
- The App needs an explicit `Platform` (`x64`/`ARM64`) and matching `-r win-x64`/`win-arm64`.
- Set `KURATAKO_HOME` to a scratch folder when running the App during development, so settings and instances stay out of the real `%LOCALAPPDATA%\KuraTako`. Also set `KURATAKO_ENVIRONMENT_KEY` to a scratch HKCU subkey (e.g. `Software\KuraTako-Dev\Environment`) before trying "設為預設" for PHP / Node.js: it otherwise rewrites the real user PATH and `PHP_INI_SCAN_DIR`.
- Building the App also needs Visual Studio's "Desktop development with C++" workload (the native linker for `KuraTako.RuntimeShim`).
- `TreatWarningsAsErrors` is on for every project (`Directory.Build.props`). Package versions are pinned centrally in `Directory.Packages.props`; `PackageReference` items carry no `Version`.

## Architecture

- **`KuraTako.Core` must stay platform-neutral (`net10.0`)** so it is testable anywhere. Anything needing Win32 / WinRT (Job Objects, `GetExtendedTcpTable`, registry, tray icon) goes in the App project or a future `net10.0-windows` platform library, behind an interface Core can define.
- **Engines are data-driven** like the macOS app: per-engine facts (id, port, config file name, `.exe` candidates relative to the binary root) live in `EngineMetadata` via `DatabaseEngineType.Metadata()`. Engine behavior (init, config generation, launch, graceful stop) lives in `EngineDriver`, switching on the engine; `InstanceProcessManager` runs the processes and `BinaryScanner` finds executables (Scoop, custom folders, managed downloads).
- **JSON**: all persistence goes through `KuraTakoJson.Options` (camelCase, readable non-ASCII). Enum wire names are fixed with `[JsonStringEnumMemberName]` and match the macOS app and the shared manifest schema (`"mysql"`, `"postgresql"`, …); don't rename them. `RemoteManifest` must keep parsing macOS-format manifests.
- **Paths**: build every path through `StoragePaths` / `InstanceDirectoryLayout` (root `%LOCALAPPDATA%\KuraTako`). Any externally supplied path component (manifest versions) must go through `StoragePaths.ManagedBinaryDirectory` / `PathSafety.IsSafePathComponent`, which applies Windows filename rules on every OS.
- **Escaping**: user-supplied values in config files, URLs or terminal commands go through `SafeFormat` (`EscapeDoubleQuotedConfig`, `PercentEncodeUserInfo`, `PowerShellQuote`). Launch processes with `ProcessStartInfo.ArgumentList`, never a concatenated command line.
- **Installer**: `installer/KuraTako.iss` (Inno Setup 7; the compiler comes from the `Tools.InnoSetup` package), per-user (`PrivilegesRequired=lowest`) like the App. Never change its `AppId`. The uninstaller finds a running App through the `KuraTako.Running` mutex created in `App.xaml.cs`; keep the two names in step. Not part of `KuraTako.slnx`, so building the solution doesn't publish.
- **Runtime shim**: `src/KuraTako.RuntimeShim` (Native AOT, always `win-x64`) is copied to `runtimes\php\shims` as `php.exe` and to `runtimes\node\shims` as `node.exe`/`npm.exe`/`npx.exe` and runs the version a project asks for; the logic is `RuntimeShims`/`RuntimeProjects` in Core, which must stay AOT-safe there (no reflection-based JSON). It passes the raw command line to `CreateProcessW` on purpose: the one exception to `ArgumentList`. Building the App publishes it when its sources changed.
- **App**: WinUI 3, unpackaged (`WindowsPackageType=None`) and self-contained, so no MSIX identity: APIs that require package identity (e.g. `ApplicationData`, some notifications) are unavailable. `app.manifest` pins `asInvoker`; never add elevation.

## Conventions

- Zero-admin and loopback-only are hard rules: no Windows services, no HKLM writes, configs bind `127.0.0.1`.
- Conventional Commits (`feat:`, `fix:`, `docs:` …); messages may be in Chinese. Keep `CHANGELOG.md` `[Unreleased]` updated.
- Branches: `develop` is where all work lands. Branch off `develop`, open the PR with `gh pr create --base develop` (GitHub's default branch is still `main`, so the base must be given), merge it with a merge commit and delete the branch. Never merge a change straight into `main`: it only receives `develop` for a release.
- Releasing: set `<Version>` in `Directory.Build.props`, move the `[Unreleased]` entries under `## [x.y.z] - <date>` (and update the link references at the end of `CHANGELOG.md`) and merge that into `develop`, then merge `develop` into `main`; on an up-to-date clean `main` run `installer/Publish-Release.ps1` (`-DryRun` builds only). It creates the GitHub Release and its tag `v<Version>` with `gh`; don't add GitHub Actions workflows.
