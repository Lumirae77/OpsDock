# QA V15 — browser consumer adapter

23 December 2026. A separate QA candidate; not a public release.

## Evidence
- 13 JavaScript session, adapter, and browser API assertions passed; 9 .NET framing and command validation assertions passed; native projects and WPF build with 0 warnings/errors.
- Real isolated Thorium DOM fixture passed: visible button invoke exactly once, replay denied, editable input, detached and sensitive elements refused, unlabeled input values not exposed.
- Real isolated native messaging v2 fixture passed: local list/bind, observe counter 0, one invoke, replay refused, counter 1, Stop, no toolbar click. Temporary QA registration cleaned. Only a loopback fixture permission was used for this test.
- WPF consumer candidate adds a local browser tab picker and one-time extension setup, reusing existing semantic MCP and local arm/start. General extension permissions are optional and requested through browser UI. The real ChatGPT Web consumer end-to-end test remains pending; no claim of general site/app support yet.

Next: manual one-time extension installation and site grant, then real ChatGPT Web acceptance on a synthetic test tab, browser scroll/navigation improvements, and ordinary desktop applications.

## Regression
Original full solution run passed 244 tests and failed one pre-existing shared UI translation coverage assertion (`Local control`). Added 26 real translation rows (pre-existing missing labels plus new browser UI). Re-ran the complete OpsDock.App.Tests suite: 166/166 passed; other solution suites previously passed 79/79 (total 245 passing across the reruns). Candidate republished after the correction.
