# QA V14 — automatic browser connection

23 December 2026. Candidate only, not a public release.

## Verified
- Real Windows, isolated headless Thorium profile, native messaging host and local DOM fixture.
- Browser auto-connected without clicking the extension toolbar; actual counter changed 0 → 1 exactly once; replay refused and Stop passed.
- 39 JS checks passed (4 automatic selection, 16 session, 10 DOM, 9 worker); Windows publish succeeded.
- Package SHA256 manifest verified 21/21; App SHA256 `E7037C739467763F6CBE59651DFEAE5CA0DE1DED13A9D52AB41CF1AEDAA6EB60`.
- Temporary registration and fixture cleaned up after the test.

## Scope and next gate
V14 is a fixture-only integration test, not a consumer browser release. The prior V13 ChatGPT Web test proved observe/invoke/observe/stop. A general browser picker, user-granted site permissions, document-bound references, navigation handling, and a fresh end-to-end ChatGPT Web acceptance test remain required. Native application support remains a separate acceptance gate.
