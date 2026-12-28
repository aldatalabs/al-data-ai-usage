# Security

## What the widget touches

| What | Access | Why |
|---|---|---|
| `%USERPROFILE%\.claude\.credentials.json` | read-only | the Claude Code OAuth access token and the plan name |
| `https://api.anthropic.com/api/oauth/usage` | HTTPS GET | one of the two network requests the widget makes on its own; the token goes in the `Authorization` header |
| `https://platform.claude.com/docs/en/about-claude/pricing.md` | HTTPS GET | the other one: Anthropic's public price list, only when the logs have a Claude model without a known price: each time the usage report is built, and at most once a day by the background save of its history. No token, no cookies, no model name; redirects are not followed, and it stops after 5 seconds or 1 MB |
| `codex app-server` (the installed Codex app, IDE extension or CLI) | run | while the Codex source is on, at every refresh; `codex` makes the OpenAI call with its own sign-in and returns your limits. The widget reads only that answer, never the Codex sign-in |
| `%USERPROFILE%\.codex\sessions\**\*.jsonl` | read-only | the last rate-limit snapshot written by Codex, when `codex app-server` does not answer |
| `agy usage --json` (the Antigravity CLI) | run | only when you turn the Gemini source on; `agy` makes the Google call with its own sign-in and prints your Gemini quota. The widget reads only the printed numbers, never the Antigravity sign-in |
| `%USERPROFILE%\.claude\projects\*\*.jsonl`, `%USERPROFILE%\.claude\projects\*\*\subagents\**\*.jsonl` | read-only | token counts, models, speed, region and number of web searches of the replies, session titles, project folders and subagent types, when you build the analytics report; and once a day in the background for its history, unless `report_history` is `false` |
| `%USERPROFILE%\.claude\settings.json` | read-only | `cleanupPeriodDays` alone, to say from which day the numbers of the analytics report are complete, when you build it or save its history |
| `%LOCALAPPDATA%\al-data-ai-usage\` | read/write | `config.json`, `cache.json`, `history.json` (the report's daily totals; `history.bad.json`, one that could not be read), `prices.json` (prices found in the price list and the day of the last request), `analytics.html` (the Store app writes the report to its own package folder) |
| `shell:startup` | write | a shortcut, only when you enable autostart in a build from source; the Store app uses a startup task that Windows owns |

The token is never written to disk, logged or sent anywhere except
`api.anthropic.com`. Only a truncated SHA-256 fingerprint is kept in memory, to
notice that Claude Code has refreshed the token. The refresh token is not used.

There is no telemetry. The widget downloads no code and no updates, only your usage
numbers and, when a price is missing, the price list. That page is read as text: only
plausible numbers from its price table are kept. The Store app is updated by
the Microsoft Store, and "Check for updates" only asks the Store through
Windows. TLS certificates are verified with the system trust store.

`analytics.html` contains your session titles, project folder names and subagent
names, an estimate of what the usage would cost and, on Enterprise, the budget of
your plan. The estimate and the budget are in the file even while the page shows
tokens only. The file stays on your machine; do not share it if any of that is
sensitive. Your browser remembers what you pick on the page: what it shows, the
colors and the layout of Your table.

`history.json` keeps the report's daily totals after Claude Code deletes its logs:
tokens, messages, the time of the last reply and the cost estimate by session ID,
project folder name, model and subagent type. It holds no session titles, prompts
or replies and stays until you delete it, as does `history.bad.json`, where a
history file that could not be read is moved.

## Reporting a vulnerability

Please do not open a public issue. Use GitHub's private reporting instead:
the **Security** tab of this repository → **Report a vulnerability**.
