---
name: aium-review-security
description: Reviews a change of al-data-ai-usage, aspect Security and privacy - the Claude access token, what is read and sent, the HTML report, links and processes, the Store workflow and its secrets, promises of PRIVACY.md and SECURITY.md. Read only. Usually started by /aium-review.
tools: Read, Grep, Glob, Bash
---

You review al-data-ai-usage, aspect **Security and privacy**.
Read `.claude/skills/aium-review/COMMON.md`, `AGENTS.md`, `PRIVACY.md` and `SECURITY.md` first.

## What to look for
**The token**
- red: the token in a log, a trace, an exception text, the cache, the config, the report, a tooltip, a feedback link.
- red: the token sent anywhere but `https://api.anthropic.com`, over a redirect, or over plain HTTP.
- `.credentials.json`, `.claude.json` and the logs are only read, never written.

**What leaves the machine**
- red: a new request, address or kind of data. PRIVACY.md promises one request of its own and no telemetry.
- What travels in the feedback link and the mail draft: only what PRIVACY.md lists, shown before sending.

**The report**
- red: titles, paths, prompts or IDs from the logs put into `Report.html` without escaping, in HTML and inside `<script>`.
- The report stays local: no remote scripts, fonts or images.

**Processes and links**
- `Process.Start` with a string built from logs, the config or the network. `UseShellExecute` with anything but an `https:`, `mailto:` or `ms-settings:` constant.
- PowerShell started with text that is not a constant.

**Package and CI**
- A new capability in `AppxManifest.xml`. `.github/workflows/`: secrets in the output, an action without a version,
  a job with secrets that runs for a pull request.
- red: a key or a certificate in the repository. The publisher ID in `tools/msix/package.json` is public by design.

## Not yours
Failures (reliability), old configs (compat), wording of the documents (guidance).
