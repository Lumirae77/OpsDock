# V16 — consumer onboarding and compact package QA

V15 passed live ChatGPT Free (one Add, 0→1, Stop). V16 keeps that browser protocol unchanged.

## Changes
- First launch shows a short, localized welcome with Start setup/Later; skipped for internal QA, autostart, and already-linked profiles. Local control remains available.
- Web and Codex connection settings collapse when connected, remain manually expandable, and show pairing code/progress when required. Rebind/unlink and plugin setup remain in details. Linked status appears in the expander header.
- One local click copies MCP URL and opens ChatGPT; extension setup copies the local path. Existing compatible native-host registration can be updated without reinstalling the same extension. Browser permission remains an explicit one-time user action.
- Consumer package root contains only OpsDock.exe launcher, Начало работы.txt and App; no QA profile, logs or credentials copied. Native libraries, helper, MCP and resources remain intact in App. QA evidence is outside the package.

## Verification
- 253 xUnit tests in complete recheck (174 App, 79 others). One initially failed unrelated scroll-broker test passed targeted and complete recheck; no relaxation. Final App 174/174 after header adjustment. 13 JS checks. 8 new setup/registration tests deliberately failed before implementation, then passed.
- Actual launcher fixture passed: child app starts with expected working directory, separate profile and QA flag.
- Actual WPF intro QA passed, rendered welcome and linked/unlinked disclosure screenshots and visually inspected. Compact linked section has dropdown and settings row; no clipping observed. Existing Stop/scope guard checks passed. Synthetic fixture run was not included in this intro invocation.
- Published package 36/36 SHA256 verified; 9 browser-component files byte-identical to V15. App SHA256 `3B32E50CA9DD95B93566CFCDDF43E10A73636660A21B2BF6398CB103295A2339`; launcher `A4453758D9FD3C7D038D230A9772EC7D312A4E6985F4FC740DDBCAF256F0163C`.

Human acceptance remains: normal first-run wizard + fresh ChatGPT Web link and selected-tab test; target around two minutes, external login/permission time not guaranteed. V15 is preserved.

## Live Free Web acceptance — 2026-12-23 20:06 MSK
Tester reported armed browser-tab scope, active start, fresh DOM observed Add and Counter: 0, exactly one invoke dispatched_unverified, fresh DOM Counter: 1, stopped. No retries. Frame and coordinate flags false. Tester noted target tab was not foreground; selected-tab DOM control worked without switching it. Browser setup still needs clearer first-run instructions (Web plugin, browser extension, local Codex MCP); setup duration unmeasured. Native Windows source and fixture cleanup pending connectivity.
