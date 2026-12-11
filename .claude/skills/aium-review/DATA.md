# Review data: the journal and the dashboard

Journal: `.local/reviews/runs.jsonl`, one JSON record per line, append only.
`log.mjs` next to this file writes and reads it. Do not edit the journal by hand.
Factory scores (`.local/factory/*/scores.json`) are read as `aspect` records with `source: "factory"`.

## Fields of every record
| Field | What |
|---|---|
| `v` | schema version, now `1` |
| `kind` | `run`, `aspect`, `decision` |
| `source` | `aium-review` or `factory` |
| `ts`, `date` | time of writing (UTC ISO) and `YYYY-MM-DD`, set by the script |
| `run` | `<YYYY-MM-DD>-<target>-r<K>`, the same in all records of a run |

## `kind: "run"`, one per run
| Field | Type | What |
|---|---|---|
| `target` | string | as given: `a44ba5c8`, `12`, `a..b`, `wt src/AiUsage/Ui` |
| `targetType` | string | `sha`, `range`, `pr`, `wt`, `default` |
| `round` | number | round `K` |
| `files`, `added`, `deleted` | numbers | size of the change |
| `triage.mode` | string | `auto`, `explicit`, `all`, `repeat`, `fallback` |
| `triage.picked`, `triage.skipped` | arrays | aspects that ran and that did not |
| `verdict` | string | `green`, `yellow`, `red`, after the coordinator's verification |
| `counts` | object | `{red, yellow, nit}` after verification |
| `removed` | number | red and yellow dropped as wrong |
| `converged` | bool | `false` if the round did not reduce red + yellow |
| `report` | string | path to the report |

## `kind: "aspect"`, one per aspect of a run
The same names as in the factory's `scores.json`.
| Field | What |
|---|---|
| `aspect` | one of the 9 |
| `findings` | red + yellow from the reviewer, before verification (nits do not count) |
| `nit` | number of nits |
| `kept` | red and yellow that passed verification |
| `false` | dropped as wrong or against `decisions.md` |
| `dup` | merged with the same finding of another aspect |
| `missed`, `fixed`, `quality`, `value`, `precision` | `null` in `/aium-review`; the factory's judge fills them in |

## `kind: "decision"`, a decision of the owner
| Field | What |
|---|---|
| `finding` | `F3` |
| `aspect`, `sev`, `file` | of that finding |
| `decision` | `rejected` (will not do) or `fixed` |
| `reason` / `sha` | the reason, or the commit with the fix |

Precision of an aspect = (`kept` - rejected by the owner) / `findings`.

## Dashboard on request
1. `node .claude/skills/aium-review/log.mjs export 30 > <scratchpad>/review-data.json`
2. The `dataviz` skill before any chart. The data is embedded in the page, no network.
3. Charts worth having: precision and number of findings per aspect, worst first; red and yellow by day; how often
   triage picks each aspect; rounds to convergence; the owner's decisions per aspect.
4. Save to `.local/reviews/dashboard.html` or publish as a private artifact.
