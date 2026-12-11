# Review triage: which reviewers a change needs

The only source of the rules for choosing aspects.
Read by the agent `aium-review-triage`, the `/aium-review` coordinator (fallback) and the factory.

Aspects (9): guidance, best-practices, correctness, reliability, performance, security, compat, design, qa.

## 1. The minimum, never dropped
| Changed | Aspects |
|---|---|
| anything | guidance |
| `Providers/`, `Report.cs`, `Report.html`, `.github/workflows/`, `tools/build_msix.cs`, `tools/msix/`, `PRIVACY.md`, `SECURITY.md` | security |
| `config.default.json`, `Core/Config.cs`, `Core/Cache.cs`, `Core/Json.cs`, `Ui/Startup.cs`, `Ui/Updates.cs`, `Ui/Native.cs`, `tools/msix/`, `AiUsage.csproj`, `app.manifest` | compat |
| `Core/Refresher.cs`, `Providers/` | reliability |

## 2. By the content of the diff
| Aspect | When |
|---|---|
| correctness | new or changed logic: conditions, states, time and time zones, percentages, the order of events |
| best-practices | a new code file, a script, a P/Invoke, or 20 new lines of code and more |
| reliability | timers, threads, the dispatcher, files read while another program writes them, the network, GDI handles, Explorer restarts |
| performance | what runs on a timer or on every redraw, reading logs, new allocations in drawing |
| security | a process or a link is opened, a file is written, data of the user is read, shown in HTML or sent |
| compat | config or cache format, package or source build, Windows 10, scaling, an API newer than the minimum Windows |
| design | anything visible: skins, menu, tooltip, toast, report, palettes, icons, texts |
| qa | a change the user sees, or a bug fix. Not needed in the factory: `aium-qa` works there |

## 3. Not needed
- Only `.md`, comments, typos: guidance alone.
- A rename or formatting without a change of logic: guidance, best-practices.
- An aspect touched only by an import line or a version: leave it out.

## 4. In doubt
- About security, compat: **include**. A miss ships to users through the Store.
- About the rest: **leave out**.

## 5. How many
Usually 2-4. More than 6 only for a really wide change, with an explanation.

## 6. Without triage
- Aspects given explicitly, or `all`: run as given.
- A repeated round: the aspects with open red or yellow findings + guidance.
