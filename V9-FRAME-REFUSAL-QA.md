# V9 frame refusal diagnostics

2026-12-23: real Free QA reported armed → active → frame_rejected, no click, stopped. DB confirmed all four jobs delivered and revoked, no active lease; frame payload erased per design. Exact cause of capture failure cannot be recovered from prior redacted response.

Reproduced status masking: native `coordinate_scope_required`, `coordinate_unavailable`, `frame_expired`, and `target_changed` were converted by SQL then Node to generic `frame_rejected`. Preserve only these known enum statuses; classify strict envelope, SQL validation/timestamp, cryptographic authentication, PNG and metadata rejections. Never include captured content, identifiers, private diagnostic strings, or permit retry. Existing frame checks, single-use witness, scope, Stop and data purge are unchanged.

Tests: red before fix; 8 unit cases, 207 actual Node/PGlite visual+coordinate cases, 44 multiline/launch with current migrations, 3 typed bindings and 28 auth-wrapper checks. Synthetic only, no real device capture/input. `frame_diagnostic_rollback.sql` restores exact V9 complete() including coordinate diagnostics. Real Free needs a fresh selected test-window frame; exact status/reason if refused.
