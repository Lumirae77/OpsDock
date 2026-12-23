# OpsDock V10 — desktop application launch integration (QA source)

Base: v9 `eb97244f1fb73b1f9e7e88c80a3145b076e4ac4e`, including the corrected live candidate QA assertion. This candidate adds an independently scoped, local app picker, WPF host, local MCP and v9-derived remote relay. The selected application's ID is an opaque 64-lowerhex grant token, not a path or AUMID; one launch, 120s, no follow-on scope. Native gate and server flag default off for web. Windows launch accepted is not proof of an open window. No auto-retry of unknown dispatches. Native application, Vercel and Supabase live setup are not replaced.

## Evidence
- Native local protocol: 119 semantic MCP and 98 native parser/policy checks (protocol-only, no Windows pipe); app host/core: 66 synthetic checks.
- Integrated Node/PGlite: 51 app relay checks, 201 visual diagnostic/rollback checks, 44 multiline/launch regression checks, 1 exact typed arm binding. Synthetic content only, no real app or device.
- Integrated native WPF Release cross-build (net10.0-windows10.0.26100.0, consumer validation) succeeded with 0 warnings and 0 errors; the earlier parallel build failed without compiler diagnostics and the single-worker retry passed. Windows actual app inventory, WPF picker, COM activation and native-to-real-Free verification remain open.
- Current app-only SQL and rollback: `modules/WebRelay/VisualFixture/app_launch_migration.sql`, `app_launch_rollback.sql`. Apply only after review and acceptance of matching native/relay on V9 schema; old prototype SQL is historical. See `APP-LAUNCH-RELAY-QA.md`.

## Acceptance order
1. Finish V9 visual click test, verify count 1 then Stop and no active lease; if unknown, never retry blindly.
2. Test current V10 app picker in Windows with fake inventory/launcher, Stop and wrong ID, inspect layout; then select one real registered app locally and request one launch in Free. User verifies that the application actually opened. Explicitly select a new window for control.
3. Test two monitors, app-specific input, browser scroll/drag and editor workflows separately. Do not equate synthetic checks with general desktop control or production release.

## V9 frame refusal diagnostic compatibility
Rebased app migration and rollback to preserve the deployed V9 bounded frame rejection reasons. 51 app relay + 207 visual + 44 multiline + 1 typed binding tests passed, and 8 frame unit tests. No V10 hosted migration or app flag activation.
