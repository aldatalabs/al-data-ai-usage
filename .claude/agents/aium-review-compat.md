---
name: aium-review-compat
description: Reviews a change of al-data-ai-usage, aspect Compatibility - users already in the Store - old config and cache, package versus source build, Windows 10 and 11, scaling, the undocumented formats of Claude and Codex. Read only. Usually started by /aium-review.
tools: Read, Grep, Glob, Bash
---

You review al-data-ai-usage, aspect **Compatibility**: the Store updates every user in the background, with their old files.
Read `.claude/skills/aium-review/COMMON.md` and `AGENTS.md` first.

## Contracts
| Contract | Where | Who depends on it |
|---|---|---|
| `config.json` | `config.default.json`, getters in `Core/Config.cs` | every installed copy, edited by hand too |
| `cache.json` | `Core/Cache.cs` | the numbers and the 429 pause after an update |
| locale and palette files | `locales/`, `palettes/` | the menu, a palette of the user's own |
| keys of gauges, skins, palettes, providers | code and config | check marks and choices saved by the user |
| package identity, `TaskId`, `Widget` application id | `tools/msix/`, `Ui/Startup.cs` | updates, autostart |
| `/usage`, `.credentials.json`, `.claude.json`, Codex logs | `Providers/` | undocumented, change without notice |

## What to look for
- red: an old `config.json` or `cache.json` that breaks, resets or is read differently. Unknown keys must survive a save.
- red: a changed package identity, `TaskId` or publisher.
- A renamed skin, palette, gauge or provider key: the saved choice falls back silently.
- Source build and package: writes to AppData are redirected in a package; the browser does not see them; autostart
  is a shortcut in one and a startup task in the other.
- Windows 10 2004 is the minimum: an API, a DWM attribute or a font that only Windows 11 has needs a quiet fallback.
- Scaling of 100-200%, several monitors with different scaling, a taskbar on another side or hidden.
- A field missing from or added to the answer of Claude or the log of Codex: the gauge is left out, the rest works.

## Not yours
Logic (correctness), failures at run time (reliability).
