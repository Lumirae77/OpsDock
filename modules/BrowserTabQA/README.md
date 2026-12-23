# OpsDock Browser Tab QA prototype — isolated, not V12 production

On 2026-12-23 the already verified V12 WPF click succeeded through ChatGPT Free. The next browser-only test (1280×855, point 640,469) got fresh frames, `input_blocked`, counter 0, Stop. Native trace: `semantic_node_refused → semantic_route_denied → legacy_route → input_blocked`. An explicitly authorized read-only probe of the restored synthetic QA browser window (1522×1017) confirmed Win32 hit belongs to the selected root/PID but UIA's first foreign structural Pane covers the point; no text/values or screenshots read. Provider identity could not be verified using limited process-query access. Do not remove the same-process and ancestor checks in the existing desktop controller. Chromium's [accessibility architecture](https://www.chromium.org/developers/design-documents/accessibility/) explains its multi-process design; Windows [UI Automation provider](https://chromium.googlesource.com/chromium/src/+/main/docs/accessibility/browser/uiautomation.md) is a unified tree.

## Design

A separate browser-native adapter, not another MCP. The prototype is deliberately bound only to `http://127.0.0.1:8765/BrowserQA.html`. The user clicks the browser extension action to grant the active tab temporarily (`activeTab`, `scripting`, `nativeMessaging`; no broad host permissions). The native host sends a fixed sequence observe → one DOM button click → observe → stop, verifies counter 0 → 1, and never accepts arbitrary JS, selectors, URLs or commands. Exact document ID and tab/window ID bound, navigation/switching away/stop/expiry revoke. No actual user sites or account data, no network except the loopback fixture server.

The native messaging host is registered only during an explicitly approved local test for Chrome/Edge/Chromium. It is not registered, installed or wired into the production MCP yet. `HTMLElement.click()` uses an untrusted synthetic DOM event, so some applications may reject it; this does not prove universal browser clicks. For production design reuse the existing MCP semantic actions through a typed native-host/app IPC, scoped explicit tab grant, fresh observation references and Stop; never arbitrary scripts or persistent all-sites permission. The [activeTab documentation](https://developer.chrome.com/docs/extensions/develop/concepts/activeTab) and [scripting API](https://developer.chrome.com/docs/extensions/reference/api/scripting) describe the necessary permissions.

## Test steps (not performed on user browser yet)

1. Publish NativeHost `dotnet publish NativeHost/NativeHost.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o NativeHost/publish`.
2. Start the fixed fixture with `python fixture/serve_qa.py` (localhost only).
3. Explicitly load unpacked extension from `extension` in a browser with extension development enabled. Verify ID `nijpnilbceaahjaiclcnkeipledhelbl`. Register host with `./Register-QAHost.ps1 -Browser Chrome` (or Edge/Chromium). Do not use any existing private profile if user does not approve.
4. Open only local QA page; click extension icon once. Observe counter exactly 1, native `browser-qa-result.log` PASS and badge PASS. Close page/server, unregister with `-Unregister`, remove QA extension by ordinary browser UI. Real MCP integration follows after adapter acceptance, not before.

## Test evidence

16 session policy, 10 DOM fixture simulation, 8 framed native host protocol and 8 mocked extension worker checks (42 total); .NET 10 build 0 warnings/errors. No real browser extension/native messaging test yet. V12 desktop build untouched.
