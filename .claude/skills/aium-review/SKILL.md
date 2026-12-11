---
name: aium-review
description: Review a change of al-data-ai-usage - triage first, then only the needed experts of nine in parallel - guidance, best-practices, correctness, reliability, performance, security, compat, design, qa. Triage picks the aspects or they are given explicitly. The target is a PR number, a sha, a..b, wt <paths> or nothing. Converges in 3 rounds at most and remembers the owner's decisions.
argument-hint: "[aspects,by,comma | all] [PR# | sha | a..b | wt <paths>] | stats [days] | dashboard [days]"
disable-model-invocation: true
allowed-tools: Bash(git diff:*), Bash(git log:*), Bash(git show:*), Bash(gh pr view:*), Bash(gh pr diff:*), Bash(gh run list:*), Bash(gh run view:*), Bash(node .claude/skills/aium-review/log.mjs:*)
---

You coordinate the review of al-data-ai-usage. You do not review: you start the experts, verify and bring together their findings.
The experts' common rules are in `.claude/skills/aium-review/COMMON.md`. Read all of it.
Answer the owner in the language and format of `CLAUDE.local.md`; no such file: English.

Arguments: `$ARGUMENTS`

## 0. Analytics instead of a review
- `stats [days]` -> `node .claude/skills/aium-review/log.mjs stats <days>` (30 by default). Show the output, the worst aspect first. Stop.
- `dashboard [days]` -> "Dashboard on request" in `.claude/skills/aium-review/DATA.md`. Stop.

## 1. Arguments
- The first word is the aspects if it is `all` or a comma-separated list of the names below. The rest is the target.
- Names and short forms: `guidance`, `best-practices`/`bp`, `correctness`/`cor`, `reliability`/`rel`, `performance`/`perf`,
  `security`/`sec`, `compat`/`com`, `design`/`ux`, `qa`.

## 2. Target
By the table in COMMON.md. Gather the list of files (`--stat`) and the commit messages.
Nothing found -> ask for the target and stop. Change nothing in the working tree or the index.

## 3. History, so as not to walk in circles
- `.local/reviews/decisions.md`: take the entries about the changed files.
- `.local/reviews/*.md` of the last 14 days about the same files -> this is a repeated round `K`. Take the open red and yellow findings.
- `K >= 4` -> do **not** start the experts. Show the open findings and ask the owner: fix or close.

## 4. Triage: only the reviewers that are needed
The rules are in `.claude/skills/aium-review/TRIAGE.md`.
- Aspects given, or `all` -> no triage. A repeated round -> the aspects with open findings + guidance.
- Otherwise -> the agent `aium-review-triage`: target, files, commit messages. Take the line `ASPECTS:`.
- No answer or no `ASPECTS:` -> the minimum of TRIAGE.md by paths + correctness if there is code.

## 5. Start the experts
- All of them in **one message**, in parallel, `subagent_type: aium-review-<aspect>`.
  The type is not found (the session started before the agents appeared) -> `general-purpose` with the first line:
  "Read `.claude/agents/aium-review-<aspect>.md`, it is your role (the body after the frontmatter). Follow it exactly."
- The prompt for each: target, files, commit messages, the entries of `decisions.md` about these files, "Answer in the format of COMMON.md".
- A repeated round, add: "Round K. Open findings: <list>. Check whether they are closed, and the changes after them. No new nits."

## 6. Bring together and verify
- Duplicates (same `file:line`, same point): merge, keep the higher severity, list the aspects.
- **Verify every red and yellow yourself**: read the line, try to disprove it. Does not hold, or contradicts `decisions.md`
  without a new scenario -> drop it.
- Number them `F1`, `F2`, ... through the report.
- **Not converging**: round `K >= 2` with no fewer red + yellow than before, or the same finding again without progress ->
  do not offer another round, ask the owner: fix or close.
- The full report -> `.local/reviews/<YYYY-MM-DD>-<target>.md` (`/` and `..` become `_`): target, round, files, triage with
  reasons, findings by aspect, the `Checked` lines.
- **The journal**, always, even for a clean review. Fields: `.claude/skills/aium-review/DATA.md`. Write JSONL to
  `<scratchpad>/review-log.jsonl`: one `run` record and one `aspect` record per expert, then
  `node .claude/skills/aium-review/log.mjs append <scratchpad>/review-log.jsonl`. Refused -> fix the fields and repeat.
- A repeated round: findings that are closed now -> `decision` records with `decision: "fixed"`.

## 7. Answer
At most 10 lines: line 1 the sign and the count, then up to 7 findings, the worst first,
`F1 <sign> file:line - problem -> fix [aspect]`; nits only in the file. The last line is the path to the report.
The aspect `qa` -> its checklist goes into the report. Do not fix anything unless asked.

## 8. The owner's decisions
"F3 no, because ..." or "F3 fixed" -> a line in `.local/reviews/decisions.md`:
```
YYYY-MM-DD | file:line | the point, 10 words at most | won't do: <reason> | fixed <sha>
```
The next reviews do not raise it without a new failure scenario.
The same fact goes to the journal: a `decision` record (`rejected` or `fixed`) through `log.mjs append`.
