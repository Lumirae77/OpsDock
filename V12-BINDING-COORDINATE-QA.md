# V12 isolated QA

V11 live Free: actual selected WPF window 638x450, point (319,250) correct; frame_expired, counter zero, all jobs delivered, Stop revoked. Native monotonic trace shows semantic preflight/fallback latency exceeds the two-second WGC proof. V12 defers one exact, unchanged WGC recapture to after read-only preflight on the owner dispatcher, retains original 15s witness, 2s proof, same scope, one-use, cancellation and revalidation immediately before dispatch. No retry or additional authority. Added finite trace categories and regression tests (21 focused PASS; prior 13 plus 8). Windows-target coordinate cross-build 0 warnings/errors. Actual native delayed fixture and end-to-end Free still require acceptance.

Binding UI: direct compact Relink and Unlink in place of disclosure, large Connect only if unlinked; same handlers/guards, clear semantic no-image label. 11 static checks PASS. V12 is not a consumer release.
