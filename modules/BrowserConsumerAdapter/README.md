# Browser consumer adapter — isolated development slice

This module is not installed or integrated into the production WPF/MCP app yet. It extends V14's fixture-only design toward locally selected ordinary HTTP(S) tabs with explicit optional browser permissions and automatic native messaging connection. Local native host only: list/bind must never be exposed to the remote MCP. One selected exact tab and document, single-use references, fresh observation after actions, Stop revokes future dispatch. Navigation currently revokes and requires a fresh local bind.

Verified on Windows: 13 JS protocol/API tests, plus a real isolated headless Thorium DOM fixture (invoke once, replay refusal, input, detached/sensitive elements and no exposure of unlabeled field values). Tests deliberately failed before implementation. This is not a new ChatGPT Web acceptance test. Native helper protocol v2, WPF picker, general MCP routing, installation, and full live QA are pending. Do not register this extension with a real browser until those are implemented.

Run `node --test session.test.mjs adapter.test.mjs browser-api.test.mjs`; `node dom-live.mjs <path-to-thorium>` starts a local fixture and separate temporary browser profile.
