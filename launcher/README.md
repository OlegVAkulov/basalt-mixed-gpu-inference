# Qwen Launcher 1.2.4

Built by local Qwen in Harness. [Development and tests](../benchmarks/experiments/20261207t120850z-qwen-launcher-124-agent-work/report.md).

A Windows WPF client for a local Basalt server. The launcher loads and unloads Qwen, shows load progress, and reads engine, pack and model update information independently. The tested implementation adds an opt-in update coordinator with an idle gate, isolated comparison, version selection, recovery and rollback.

## Build and test

Use Windows with the .NET 10 SDK and the Windows Desktop Runtime. PowerShell 7 runs the launch script and the test fixtures.

```powershell
Copy-Item basalt-profile.example.json basalt-profile.local.json
dotnet run --project tests/QwenLauncher.Tests -c Release
dotnet publish src/QwenLauncher -c Release -o publish-test/QwenLauncher
```

The default suite runs 55 portable checks. Append -- --local-installation to the test command for the two local wiring and shortcut checks.

The example profile also serves as the configuration fixture for the test suite. Set `launcherPath` to the absolute path of your reviewed local script before using the Start button. The example pairs port 18131 with the patched Peer configuration and its existing alias. Keep the local profile outside version control.

Use `QWEN_LAUNCHER_DATA_DIR` to choose a separate state directory for a test build. An off-screen WPF check is available through `--smoke --smoke-report=<path>`. The status-only live suite uses `--live` and reads the configured endpoint.

## Update scenarios

Auto-update starts disabled. A real update requires trusted local build, comparison and switch scripts configured in `updates-scenarios.local.json` in the data directory. Each configured command specifies an executable, script and fixed argument array. See [the scenario contracts](src/QwenLauncher.Core/ScriptScenarios.cs) and [the candidate manifest](src/QwenLauncher.Core/UpdateManifests.cs).

Pin the engine source, patch series and weight SHA-256. Keep a working copy for rollback. Supply the actual engine flags in the candidate manifest. For an exclusive Peer profile, that includes `--resident-experts` and `--peer-exclusive`: the snapshot's fallback comparison flags do not add them. Test any real switch separately before enabling automatic apply.

## Validation scope

The update controls, candidate contract, rollback and related cases were exercised with stubs. The native window and version information were checked in an off-screen smoke run against the already loaded Basalt endpoint. A full automatic engine upgrade against the working endpoint remains a separate integration test.

[Live continuation and test evidence](../benchmarks/experiments/20261207t080348z-qwen-launcher-exclusive-peer-continuation/report.md).
