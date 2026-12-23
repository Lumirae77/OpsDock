# V12 Free visual acceptance — 2026-12-23

**PASS — one scoped synthetic WPF button through ChatGPT Free.**

- Native Windows x64 candidate at source `4eb5ff8329cc290e45ecc1401b580f97784b1788`, 407 automatic checks, package manifest 12/12.
- Native synthetic covered-button fixture with deliberately delayed worker (>2 seconds): count 1, physical cursor unchanged, replay refused; exit 0.
- Live ChatGPT Free browser: fresh selected WPF image 638×450, one coordinate request returned `dispatched_unverified`, renewed frame visibly showed counter 0 → 1; Stop returned `stopped`. Backend six jobs delivered, lease revoked, no active lease after test.
- Local bounded trace: recapture_proof_begin → recapture_proof_same → semantic_route_terminal → dispatched_unverified → agent_coordinate_complete_sent. Confirms post-preflight exact-frame proof and dispatch; the follow-up frame verifies actual effect.

This confirms the selected synthetic WPF click path, not universal browser/app control, drag, scroll, or all possible UI. Existing V12 binary unchanged. Continue real-application acceptance in an isolated test window before a consumer release.
