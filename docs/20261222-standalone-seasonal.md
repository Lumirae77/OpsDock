# Standalone consumer entry and seasonal appearance candidate

- The consumer home is available immediately, with pointer-free control as primary action; no Desktop Commander readiness or browser verification gate. The tray no longer polls its process status on startup.
- Legacy screen sharing and usage statistics are visibly optional, subordinate. They remain for compatibility, not a prerequisite for UI Automation.
- The holiday overlay follows the local date and updates at midnight (up to one minute late). Auto/Off stored in consumer-appearance.json. Auto includes New Year (Dec 24–Jan 7), Halloween (Oct 27–Nov 1), Valentine's Day (Feb 13–14), International Women's Day (Mar 8), Earth Day (Apr 22). Holiday art is a static tint and badge; base theme and accent remain unchanged. High Contrast suppresses art. No external dependencies.
- Previous full QA and installed version unchanged. The new start QA is `--verify-consumer-intro` with a separate disposable profile, verifies home and primary semantic window.
- Acceptance requires Windows launch, settings persistence, interaction at 125% DPI and real local MCP/UIA session. Linux cross-build alone is not evidence of live WPF execution.

**Superseded by [Scoped semantic UI QA](20261222-scoped-semantic-ui.md):** current seasonal ranges and multi-scope behavior are documented there.
