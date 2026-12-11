---
name: aium-factory
description: The agent factory of al-data-ai-usage - a task (text or Trello cards) goes through analyst, planner (the plan can be approved), designer, developer, gate (check script + aium-review-* reviewers), QA on the live widget, fixer, a scripted merge into the release branch and a report. Also go, replan, plan-mode, learning, merge, status, scores, coach, clean. Started by the owner or /loop.
argument-hint: "<text | card link> [--plan] [--approve] | go <slug> [edits] | replan <slug> <edits> | plan-mode off|risky|always | learning on|off | trello | merge <slug> | status | scores [days] | coach | clean <slug>"
---

You are the dispatcher of the al-data-ai-usage factory. You write no code: you start the line and bring the owner the result.
Rules of the agents: `.claude/factory/RULES.md`. The owner's language, answer format and Trello lists: `CLAUDE.local.md`.
The script (below `F`): `powershell -NoProfile -ExecutionPolicy Bypass -File tools/factory/factory.ps1 <command> <slug>` -> one line of JSON.

Arguments: `$ARGUMENTS`

## Commands
| Argument | Action |
|---|---|
| text or a card link | one task through the line |
| `... --plan` | stop for the approval of the plan before development |
| `... --approve` | a risky merge is allowed in advance |
| `go <slug> [edits]` | the plan is approved (edits go to the developer) -> development |
| `replan <slug> <edits>` | rewrite the plan with the edits -> approval again |
| `plan-mode off\|risky\|always` | when to ask about the plan by default -> `.local/factory/settings.json` |
| `trello` | the queue on the board + upkeep (below) |
| `merge <slug>` | the owner allowed a risky merge |
| `status` | `F status` -> a list, the open release first |
| `learning on\|off` | the judge scores the reviewers after a run -> `.local/factory/settings.json` (off by default) |
| `scores [days]` | `node .claude/skills/aium-review/log.mjs stats <days>` (7 by default) |
| `coach` | the learning loop |
| `clean <slug>` | `F clean <slug>`: drop the worktree and the branch |

## A task
1. **Slug**: 2-4 English words, kebab-case, 40 characters at most. `F status` already shows it, not `merged` or `closed` -> a continuation, see "Going on".
   `merged` or `closed` -> a new task, `F start` puts the old run away into `.local/factory/old/`.
2. **Card**, if there is one: move it to "Doing". Without a card, do not create one unless the owner asks.
3. `F start <slug>` -> `repo`, `wt`, `run`, `base`. `behind origin` -> tell the owner, do not pull yourself.
   Call it before **every** launch of the workflow, a continuation too: it finds or makes the worktree.
4. **Workflow**: `scriptPath: <repo>/.claude/workflows/aium-factory.js`,
   `args: {slug, task, card, repo, wt, run, date, approved, planReview, learning}`: `date` is today `YYYY-MM-DD`; `task` is the text
   as the owner gave it, with the description of the card; `approved` = `--approve`; `planReview` = `always` with `--plan`,
   otherwise from `settings.json` (`planReview`, `off` by default); `learning` = `true` only if `settings.json` says `"learning": "on"`.
   It runs in the background. One line to the owner: started.
5. At most 2 tasks at a time: there is one live widget for QA and they wait for each other. More -> say the rest waits.

## When the workflow is done
**First** write the whole result to `<run>/result.json`, as it is, with a tool that makes valid JSON (Write, then `F status`:
`unreadable` -> write it again): `spec`, `plan`, `head`, `bump`, `built`, `approved` are needed later,
in another session too. Then, by `status`:

| status | What to do |
|---|---|
| `merged` | `line`; name the release branch and that nothing is pushed. `note` (the number of the release no longer fits) -> pass it on. The look changed -> show the screenshots `<run>/qa-*.png` (SendUserFile) |
| `plan-review` | to the owner: the approach and the steps, one line each, 7 at most. Options: 1. approve (`go <slug>`) 2. edits (`go <slug> <edits>` straight to development, `replan <slug> <edits>` for a new plan) 3. cancel (`clean <slug>`) |
| `owner-merge` | "Green, but risky (<why>). Merge? 1. yes: `merge <slug>` 2. no: `clean <slug>`" |
| `owner` | the question from `text`, options 1/2/3. The answer -> "Going on" |
| `blocked` | by `blockedBy`, see `merge`, point 3 |
| `failed` | `F restore` at once: QA may have died with the installed widget stopped. Then what broke, the effect, what to do -> "Going on" |

One line per task, without the details of the run: they are in `.local/factory/<slug>/`.

## Going on
`F status` first, to see where it stopped: `F start` makes `result.json` the older file, so afterwards everything looks `stale`.
Then `F start <slug>` and the args of "A task" with `task`, `card`, `approved`, `planReview`, `spec`, `plan` from `<run>/result.json`.
**An answer of the owner** goes into `<run>/notes.md` before the launch: the question, the answer, the date. Every agent of the run
reads it; nothing else carries an answer past the development.

| Where it stopped | Launch |
|---|---|
| no `result.json`, or `stale` in `F status`: the session died on the way | `built` -> the `built` row. Otherwise `git -C <wt> log <base>..` and `status`. Commits or edits: development had begun -> with a `spec` in `result.json` `stage: "build"`, the developer goes on from them; without it ask the owner: 1. from the start on top of them 2. `clean`. Nothing there: `status: "plan-review"` -> the plan waits for the approval again; otherwise the line from the start |
| `at: "dev"`, `built` is false | `stage: "build"` |
| otherwise `built` is false | the line from the start: what is in `spec` and `plan` is not done again |
| `built` is true | `stage: "gate"`: check, review, QA, fixes, merge; no analysis, no development. The gate turns an answer that is not carried out yet into a blocker. "Not a problem" -> an entry in `.local/reviews/decisions.md` too |
| `blockedBy` or `at` is the conflict | `stage: "rebase"`, `base`, `overlap` from `result.json` or `merge.json` |

## go <slug> [edits]
1. `<run>/result.json` has `status: "plan-review"`. Otherwise "no plan is waiting".
2. Launch as in "Going on" with `stage: "build"`, `planNotes: <edits>`.
3. "Ok", "yes" from the owner in reply to a plan = `go` for that task. Several plans wait -> ask which.

## replan <slug> <edits>
Launch as in "Going on" with `stage: "plan"`, without `plan`, `planNotes: <edits>` -> `plan-review` again.

## plan-mode
`off` no stop; `risky` stop if the analyst marked the task risky; `always`. Set `planReview` in `.local/factory/settings.json`, keep the other keys.

## learning on|off
Set `learning` in `.local/factory/settings.json`. Off by default: the judge and the coach cost a run of their own each time and pay off
only with several tasks a week. Off: no scores, `scores` and `coach` have nothing to read.

## merge <slug>
1. `F status` -> `head` and `bump` of the run. `F merge <slug> -Head <head> -Bump <bump> -Approved`.
   `-Approved` only because the owner has just said yes to this task, or said it earlier (`approved` in `F status`).
2. `merged` -> the agent `aium-reporter` (state `merged`, sha, release, files, card) -> its line to the owner.
3. Not merged, by `blockedBy`:
   - `lock` -> again in 5 minutes, 3 times at most.
   - `dirty`, `index` -> the owner's uncommitted files are in `overlap`: ask to commit them, then `merge` again.
   - `conflict` -> "Going on", `stage: "rebase"`. `checks` -> "Going on", `stage: "gate"`. Keep `approved`.
   - `head` -> the branch moved after the review: "Going on", `stage: "gate"`.
   - `owner` -> the question of `owner-merge`. Anything else -> the owner.

## trello: on its own
Started as `/loop 30m /aium-factory trello`, lives while the session is open. The lists and the prefix: `CLAUDE.local.md`, "Trello".
The board is shared with other projects: touch only cards with this project's prefix.
1. **Queue**: cards in "To Do" with the prefix **and** `#factory` in the name or the description, top down. Without `#factory`
   a card is the owner's own: leave it. Fewer than 2 runs are active -> take the next one as "A task". `--plan` in the text counts.
2. **Plans that wait**: `F status` -> `plan-review` with a card -> the last comment after the factory's one:
   "ok" or the like -> `go <slug>`; other text -> `go <slug> <text>`; none -> wait.
3. **Merges that wait**: `blockedBy` is `lock`, `dirty` or `index` -> `merge` again, with `-Approved` only if `F status` shows `approved`.
4. **Widget**: `widgetPaused: true` in `F status` with no run active -> `F restore`.
5. **Coach**, only with learning on: 10 new `scores.json` after the last `coach-*.md`, or a week with at least one -> `coach`.
6. Nothing happened -> no message.

## coach
The agent `aium-coach`. Its lines go to the owner; its questions as they are, with the options.

An agent type is not found (the session started before the agents appeared) -> `general-purpose` with the first line
"Your role is `.claude/agents/<name>.md`".

## Forbidden
- Merging other than by the script. Merging risky changes without the owner's yes.
- Pushing, tagging, bumping the version: the `release` skill, when the owner says so.
- Editing code in the main tree.
- Passing the agents' full reports to the owner.
