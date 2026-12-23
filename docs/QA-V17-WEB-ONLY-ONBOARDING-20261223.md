# V17 — Web-only consumer onboarding (QA candidate)

V16 live Free browser test accepted at 20:06 MSK, including inactive target tab, one Add and verified 0→1 with Stop. No change to browser session protocol, selected-tab scope or backend authorization.

- Consumer UI: ChatGPT Web and local control only; local MCP selector and overlay copy hidden in consumer builds. Dev build behavior and local server preserved in docs/DEVELOPER-LOCAL-MCP.md.
- Welcome explains computer binding, adding Web MCP, optional one-time browser extension and session preparation. A button opens the recognized default Chromium-family browser extensions page and copies extension directory. Registered/running known-browser executable, fixed internal URL; if unsupported or unavailable, opens extension folder and provides manual instructions. No automatic broad permission, extension installation or session activation. Existing site grant remains applicable.
- Root guide updated, welcome body scrollable, prior V16 separate package untouched.

## Checks
- Linux .NET 10.0.404 Windows-target WPF cross-build succeeded (0 warnings, 0 errors), OpsDockConsumer + OpsDockConsumerValidation + OpsDockModernCapture true.
- ConsumerWebSetupChecks: 4 setup policies and 8 browser URL/default mapping checks pass; red before new behavior. Node BrowserConsumerAdapter 13/13 pass, unchanged.
- Windows PC unavailable (environment status offline); native UI screenshots, actual browser-opening behavior, full Windows xUnit, self-contained packaging and actual Free live acceptance not run for V17. On reconnect, sync this branch into a separate source folder, preserve V16, run intro QA and test the extension CTA on Windows with actual browser, then publish separate package and notify tester.
- V16 local 127.0.0.1 fixture cleanup pending connectivity; its 30-minute self-timeout is expected, check exact process/port before stopping. Obsidian remote note updated; local vault sync pending.

## Windows validation — 20:26 MSK
Tutunya reconnected. V17 source overlay 11/11 Git blob hashes verified in separate E:\Development copy. Native Windows regression 253/253 (174 App, 79 others), 12 setup routing/policy checks and 13 JS tests pass. Self-contained single-file publish succeeded. Actual isolated WPF intro and disclosure checks exit 0; reviewed welcome and linked/unlinked screenshots at 125% DPI. No clipping, no visible Codex transport selector; Stop and local session boundaries unchanged. Fixture test not run in intro invocation. Default browser confirmed ThoriumHTM with per-install suffix and installed thorium.exe; mapping covered, actual opening and Free live V17 not yet verified.

Package `E:\Development\OpsDock\versions\20261223-consumer-glass-web-QA-v17-web-only`, root OpsDock.exe, Начало работы.txt, App. 36/36 SHA256 verified; 9 static browser adapter files byte-identical to V16. Generated V16 native-host manifest removed from V17 only; no prior profile copied. App SHA256 `D68DDF45FEECF94B3BCEED771AAEA026D91A6C9A7D168FFE09431A9B5B19A08C`. V16 fixture PID absent/port 8767 not listening. User given new package and two distinct manual checks: extension page and selected empty Notepad text/Stop via Free. No browser fixture retest required unless regression arises.

## Live Free ordinary app acceptance — 20:38 MSK
Tester reported selected empty Notepad, active, UIA editor set_text, exactly requested `OpsDock V17 — проверка`, `{ok:true,status:"verified",mustObserveAgain:true}`, Stop `stopped`. Real ordinary-app text route confirmed. Extension-page CTA not explicitly confirmed. User requested V18: one setup window in MCP → extension → device link order; four scope choices only with automatic methods; keep control panel open; tray exit dialog above visible panel; shorter Local OpsDock label; smaller translucent rounded pointer and whole app glass style.
