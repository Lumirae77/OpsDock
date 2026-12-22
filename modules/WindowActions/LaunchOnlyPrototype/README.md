# Launch-only prototype — isolated v6.1 QA

This standalone prototype is deliberately not included in OpsDock.sln or shipping binaries. It adds no live tool and does not change the normal selected-window session. Its visible WPF QA UI lets the local operator choose YouTube or Yandex Music, arm once for two minutes, simulate a request, and Stop. It always injects a fake launcher; running it cannot open browsers, operate the desktop or expose a listener. The typed real `WindowsUriLauncher` compiles against Windows WinRT but is **not instantiated or executed**. No actual OS launch or real ChatGPT interaction was performed here.

## Working pieces

- `Core/LaunchGrant.cs`: opaque local 64-hex lease, subject and epoch check, two-minute exact allowlist, local-only Arm, Start, atomic consume before dispatch, Stop/local Stop, expiration, cancellation, stale completion protection. Browser acceptance is not loaded verification. `Caller` is a transport-supplied identity: this standalone module assumes it has already been authenticated by the existing local pipe/provider; it does not authenticate JWTs or mint remote device credentials. No caller/lease supplied by model arguments.
- `Core/LaunchToolBroker.cs`: fixture adapter for only semantic_status/start/open_url/stop. Strict `{url}` enum and empty other args; no ordinary observe/action/frame/point, no remote local_arm. `semantic_open_url` is exposed only in this test fixture, never in the current production tool list.
- `Windows/`: local WPF fake UI and compiled typed `Windows.System.Launcher.LaunchUriAsync` adapter (Microsoft URI API). `LaunchUriAsync` may use Windows internal shell execution mechanisms for desktop handlers; no arbitrary shell command, executable or args are supplied. Invocation contract: launcher must start OS dispatch synchronously before returning its asynchronous result, and recheck cancellation immediately before dispatch. Future WPF wiring invokes it on the local UI dispatcher. OS true means accepted; URL rendering remains unverified.
- `DatabaseFixture/prototype_migration.sql`: test-only migration for sanitized baseline queue. `device_arm_launch` trusted native device-authenticated route only, exact URI, same owner/credential checks and fresh lease; old ordinary grant removed atomically. Separate lease fields constrain launch-only status/start/open_url/stop, ordinary scopes cannot launch, start receipt active required, launch consumed before queue, dedup and Stop priority, sanitized completion never claims loaded. Existing production migration, relay and normal `device_arm` source unchanged. The new function is inaccessible to anon/authenticated/service_role; only current restricted backend can call. If ever integrated, native route must be explicitly vetted and separate from MCP OAuth route; server-side grant cannot substitute for local UI consent.

## Repeatable checks (no network/real launch)

From repository root, with .NET 10 SDK:

```powershell
dotnet run --project modules/WindowActions/LaunchOnlyPrototype/Checks/LaunchOnly.Checks.csproj -c Release
dotnet build modules/WindowActions/LaunchOnlyPrototype/Windows/LaunchOnly.Windows.csproj -c Release
npm.cmd ci --prefix modules/WebRelay/pgqa --ignore-scripts --no-audit --no-fund
node modules/WindowActions/LaunchOnlyPrototype/DatabaseFixture/test_launch_queue.mjs
```

Verified: 47 native mock checks, WPF+WinRT compile 0 warnings/0 errors, 37 in-memory Postgres launch queue checks. Covers exact HTTPS and spoofed scheme/host/userinfo, extra/duplicate JSON fields, two permitted targets, no selected-window expansion, unauthorized identities/leases/epochs, allowed URL mismatch, expiry, Start required, concurrent duplicate, replay, one-shot, Stop before/during, late completion and new epoch, launch false/unknown and loaded_verified=false, private-role boundaries. The test broker intentionally rejects all ordinary window operations. The underlying SQL test fixture exercises both existing ordinary scope and the separate launch scope.

## Remaining integration gates

1. Native checkout: expose a separate local launch-only permission mode in the actual app UI; selected-window control stays unchanged. Connect actual `SemanticConnectionHost` to launch gate only for a locally armed launch-only epoch. Preserve local Stop, identity-bound lease and no screen capability. Existing selected browser navigation remains via observed supported controls in that same window; no forced Enter/new tab or fallback to URI launcher. Actual control of the new browser requires a separate local selection/arm.
2. Add a private native-device route to the reviewed relay for `device_arm_launch`, bind exact URL/lease/epoch in the existing authenticated agent, declare `semantic_open_url` only with honest state/metadata, and route status/start/open/stop. MCP does not create launch grants; no app or command-string tools. Test relay authorization, route and native bridge against a synthetic endpoint, including cancellation/Stop races and stale app identity. **No live relay changes made.** The source-only migration is executable and tested only with local in-memory baseline, not applied to actual DB. Actual live schema differs over time and needs review before migration.
3. Real Windows URI launch path: separately reviewed visible authorization, then test only allowed synthetic user environment as requested; verify actual browser UI with human confirmation. The OS receipt cannot be used to claim page load. Real client natural-language selection is unverified for launch; do not promise it yet. Broader sites, paths, or `open_application` are intentionally absent.

Primary sources: https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-default-app ; https://learn.microsoft.com/en-us/uwp/api/windows.system.launcher.launchuriasync ; https://developers.openai.com/plugins/build/mcp-server .
