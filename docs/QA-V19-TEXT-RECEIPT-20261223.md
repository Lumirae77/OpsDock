# V19 - exact text receipt after a title change (QA)

V18 live regression: a user-confirmed text edit was performed, but the tool returned a revoked/expired result before the next observation. This is a receipt failure, not evidence that no edit occurred. Do not retry an uncertain edit.

A native synthetic WPF fixture changes its title in TextChanged while retaining the same selected window and editor. V18 reproduced `target_changed_after_dispatch` despite exact write and unchanged window identity. V19 retains the original strict pre-dispatch proof and checks stable window, root UIA and element identities, type, enabled/visible state, password classification, descendant chain, bounds and authorization for the bounded post-dispatch readback. Only mutable names/titles can differ after a completed text dispatch; no additional action is issued. A changed identity or revoked authorization still fails closed. No relay schema, deployment, or lease duration changes.

Verification in Windows: 253/253 xUnit regression tests passed; the portable `tests/TitleReceiptChecks` native fixture returned `status=verified; exact_write=True; title_changed=True; same_identity=True`. Its strict exit code is zero only on verified receipt. This is a confirmed reproduction and fix, not proof of the exact cause of the earlier real Notepad session. A fresh live text+frame+Stop acceptance remains required.
Package: separate V19 x64 self-contained, 36 entries, 34 byte-identical to V18. App SHA256 A075533E776C4DC99243A6A72C1C099A5776CC73E5BE56776759C28276658AE3. No profile included.

Live acceptance, 21:42 MSK: repeat failure. Exact text appeared in the user-selected Notepad, action returned revoked_or_expired, frame idle, stop idle. DB job cancelled before expiry; no receipt. The synthetic title fix is valid, but the live hybrid workflow is not accepted. No replay. Next: isolate post-dispatch revocation/timeout and add content-free diagnostics.
