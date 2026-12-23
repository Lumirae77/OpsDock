# V25 panel and audio QA — source candidate, not release
- Retain the single session panel lifecycle; prevent independent dialog lifetime/focus regressions and keep explicit Stop available.
- Refine local voice capture, playback, device selection and settings without removing the existing scoped control behavior.
- Retain V22 bounded semantic sequence and V23 optional post-action verification. Public relay config remains generic; hosted QA is managed separately.
## Verified
- 14 lifecycle checks passed; 40 local/audio checks passed.
- 143 generic relay checks passed (49 sequence + 43 verification + 51 app-launch), in-memory fixtures only.
- Full self-contained Windows publish passed; WPF warnings-as-errors build: 0 warnings, 0 errors.
- Final native source snapshot verified against the built candidate, excluding binary output and machine-specific profiles.
## Pending manual acceptance
Live panel interaction/focus, settings behavior, microphone/device switching and actual speaker playback on Windows still require user testing. No new public release or main merge; source-only QA branch.
