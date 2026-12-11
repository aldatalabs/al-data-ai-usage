# The agent factory

You give a task, the agents bring it to a merge in the release branch. It runs locally, in Claude Code.
The release itself stays with the owner: a tag ships to the Store.

## Giving a task
| How | Command |
|---|---|
| One task | `/aium-factory <text>` or a link to a Trello card |
| Show the plan first | `/aium-factory <text> --plan`, then "ok" or `go <slug> <edits>` |
| When to ask about the plan by default | `/aium-factory plan-mode off\|risky\|always` |
| Allow a risky merge in advance | `/aium-factory <text> --approve` |
| Allow it afterwards | `/aium-factory merge <slug>` |
| The queue on the board | `#factory` in the name or description of a card in "To Do"; in an open session `/loop 30m /aium-factory trello` |
| State | `/aium-factory status` |
| A review of a change made by hand | `/aium-review [aspects] [target]` |

## The line
```
analyst -> planner (not for a small task) -> [the owner approves the plan, optional] -> designer (if the look changes) -> developer
  -> check (script) -> reviewers || QA on the live widget -> gate <-> fixer (3 rounds at most)
  -> merge into release/X.Y.Z (script) -> reporter
  -> the owner: the release skill
```

| Agent | Does | Writes |
|---|---|---|
| `aium-analyst` | facts: code, decisions, similar tools, platform -> criteria, risk, size, version bump | research.md, spec.md |
| `aium-planner` | 7 steps at most: files, checks, risks | plan.md |
| `aium-designer` | states, sizes, palette fields, texts, a mockup of the options | design.md, mockup.html |
| `aium-dev` | code, locales, config defaults, docs, changelog | commits in `factory/<slug>` |
| `aium-review-triage` | picks the reviewers by the diff (TRIAGE.md) | |
| `aium-review-*` (8) | guidance, best-practices, correctness, reliability, performance, security, compat, design | |
| `aium-qa` | every criterion on the running widget | qa.md, screenshots |
| `aium-gate` | verifies the findings, a verdict for a sha | gate.md |
| `aium-fixer` | closes the blockers, resolves a conflict with the release branch | fix-K.md, commits |
| `aium-reporter` | Trello, journal, one line for the owner | |
| `aium-judge`, `aium-coach` | only with learning on, see below | scores.json; RULES.md, COMMON.md |

`/aium-review` has a ninth aspect, `qa`: in the factory `aium-qa` does it.
A small task (up to 100 lines) skips the planner; a change of documents only skips QA; code the widget does not run
(scripts, agents) is checked by commands, without taking the installed widget away.

## Safeguards
- **The script merges**, not an agent: `tools/factory/factory.ps1 merge`. Rebase, check, `--no-ff` into the open release branch.
  No open release: the script makes `release/X.Y.Z` from `main`, numbered by the size of the change.
- **Nothing is pushed, tagged or bumped.** That is the `release` skill.
- **Risky paths** wait for the owner's yes: CI, the Store package, agent rules, PRIVACY and SECURITY, the token,
  autostart and updates, the project file, a removed config key, a new network address. The list is `$RiskyRules` in the script.
- **check** stops: a build with warnings, a locale out of step, a new package, a version bump, text that is not English,
  keys and packages, paths of a real user, private e-mail addresses, links to the board.
- Each task has its own worktree, `.claude/worktrees/<slug>`: the main tree is not touched, unless the release branch
  is checked out there. Then files with uncommitted changes block the merge.
- A conflict with the release branch: the script stops and leaves the branch as it was. The fixer resolves it in the worktree,
  then check, review and QA run again.
- A run that died goes on from where it stopped: after development straight to the check, not from the analysis.
- Not converged in 3 rounds, or a decision is missing: a question to the owner, with options.

## QA and the installed widget
Only one widget runs per session, so `factory.ps1 run` takes the installed one away for a minute or two:

1. builds the worktree, stops the installed widget, starts the Debug build;
2. gives it a throwaway profile, new for every run (`LOCALAPPDATA` and `USERPROFILE` point into the run folder), with a copy
   of the settings and the cache but **without the access token**: no click in a test can spend a request of the rate-limited endpoint;
3. runs the QA script, which drives the widget with `tools/factory/widget.ps1`: messages to its own windows, no real cursor;
4. stops the Debug build and starts the installed widget again.

`-Before` does the same with the code the branch started from, to compare the drawing pixel by pixel.

Interrupted half-way: `factory.ps1 restore` puts the installed widget back.
What only the package shows (startup task, Store updates, AppData redirection) QA lists for the owner.

## Learning, off by default
`/aium-factory learning on` adds two agents. They cost a run of their own, so they pay off with several tasks a week, not with one a month.

1. The **judge** scores each reviewer after a run: precision, value 0-3, misses. Silence without misses is good.
   `/aium-factory scores 30` shows the result.
2. The **coach**, weekly or after 10 runs, looks for repeats and fixes them in place: at most 3 changes a week in
   `RULES.md` (20 rules) and in `COMMON.md` (15 rules), each with a date and proof. What code can catch goes to the owner
   as a proposal for `check`. Switching off a reviewer is always a question.
3. After 14 days the coach looks whether a rule helped. It did not: the rule goes.

## Where things are
| What | Path |
|---|---|
| Rules of the agents | `.claude/factory/RULES.md` |
| Agents | `.claude/agents/aium-*.md` |
| The line | `.claude/workflows/aium-factory.js` |
| Dispatcher, review | `.claude/skills/aium-factory/`, `.claude/skills/aium-review/` |
| Script, widget driver | `tools/factory/factory.ps1`, `tools/factory/widget.ps1` |
| Runs, journal, scores, reviews | `.local/` (not in git); `.local/factory/<slug>/result.json` is the state of a run |
| Settings: when to ask about the plan, learning | `.local/factory/settings.json` (not in git) |
| Owner's language, answer format, Trello | `CLAUDE.local.md` (not in git) |

## Limits
- The factory runs from the main tree, from whatever branch is checked out there. So a change of the factory itself goes
  straight to `main`, and from there into the open release branch: on a branch without it there is no factory.
- It works while the Claude Code session is open and the computer is on.
- New agents and skills appear in a session started after they were added.
- At most 2 tasks at a time: QA of one waits for the widget of the other.
