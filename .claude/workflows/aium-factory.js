export const meta = {
  name: 'aium-factory',
  description: 'al-data-ai-usage: one task through analyst, planner, designer, developer, gate, QA on the live widget, fixer, a scripted merge into the release branch and a report',
  whenToUse: 'Started by the skill /aium-factory. args = {slug, task, card, repo, wt, run, date, approved, stage, planReview, learning, spec, plan, planNotes, base, overlap}',
  phases: [
    { title: 'Analysis', detail: 'facts, specification' },
    { title: 'Plan', detail: 'steps, files, checks; the owner may approve it; a small task goes without' },
    { title: 'Design', detail: 'only if the look changes' },
    { title: 'Development', detail: 'worktree, branch factory/<slug>' },
    { title: 'Gate', detail: 'check script, reviewers, verdict' },
    { title: 'QA', detail: 'the criteria on the running widget' },
    { title: 'Fix', detail: '3 rounds at most' },
    { title: 'Merge', detail: 'script, into release/X.Y.Z; risky: after the owner' },
    { title: 'Scores', detail: 'the reviewers, only with learning on' },
    { title: 'Report', detail: 'Trello, journal' },
  ],
}

// ---------- input ----------
const A = args || {}
if (A.dry) {
  log('Factory: dry run, no agents')
  return { status: 'dry', args: A }
}
for (const k of ['slug', 'task', 'repo', 'wt', 'run']) {
  if (!A[k]) throw new Error('args.' + k + ' is empty: start it through /aium-factory')
}
const fwd = (p) => String(p).replace(/\\/g, '/')
const REPO = fwd(A.repo), WT = fwd(A.wt), RUN = fwd(A.run), SLUG = A.slug
const MAX_ROUNDS = 3
// stage: all, the whole line; plan, analysis and plan only; build, from design on, spec and plan are approved;
// gate, the code is committed, check and review it; rebase, the same after resolving the conflict with args.base
const STAGE = A.stage || 'all'
const BUILT = STAGE === 'gate' || STAGE === 'rebase'
if ((STAGE === 'build' || BUILT) && !A.spec) throw new Error('stage ' + STAGE + ' needs args.spec, from result.json')
// planReview: off | risky | always, when to stop for the approval of the plan
const PLAN_REVIEW = A.planReview || 'off'
const F = `powershell -NoProfile -ExecutionPolicy Bypass -File "${REPO}/tools/factory/factory.ps1"`
const CTX = [
  `Factory task, slug: ${SLUG}`,
  `Main tree (the owner's, read only): ${REPO}`,
  `Task worktree (the code is here): ${WT}, branch factory/${SLUG}`,
  `Run folder: ${RUN}`,
  `Factory script: ${F} <command> ${SLUG}, with a 10 minute timeout for the shell call`,
  `Factory rules: ${REPO}/.claude/factory/RULES.md, read them first.`,
  `The owner's answers to questions of this run: ${RUN}/notes.md, if there is one. They outrank the specification, the plan and the findings.`,
].join('\n')

// ---------- schemas ----------
const str = { type: 'string' }
const bool = { type: 'boolean' }
const num = { type: 'number' }
const strs = { type: 'array', items: str }
const size = { type: 'string', enum: ['S', 'M', 'L'] }
const obj = (properties, required) => ({ type: 'object', properties, required: required || Object.keys(properties) })

const SPEC = obj({
  title: str, goal: str, acceptance: strs, paths: strs,
  needsDesign: bool, risky: bool, riskReason: str, size,
  bump: { type: 'string', enum: ['patch', 'minor', 'major'] },
  dirtyOverlap: strs, insights: strs, blocked: str,
}, ['title', 'goal', 'acceptance', 'paths', 'needsDesign', 'risky', 'size', 'bump', 'insights', 'blocked'])
const PLAN = obj({
  approach: str,
  steps: { type: 'array', items: obj({ what: str, files: strs, check: str }) },
  needsDesign: bool, designAsk: str, risks: strs, size, blocked: str,
}, ['approach', 'steps', 'needsDesign', 'size', 'blocked'])
const DESIGN = obj({ summary: str, files: strs })
const DEV = obj({ head: str, commits: strs, files: strs, checkOk: bool, notes: str, blocked: str },
  ['head', 'files', 'checkOk', 'blocked'])
const CHECK = obj({
  ok: bool, head: str, base: str, files: strs, visible: bool, added: num, deleted: num,
  risky: strs, failures: strs, warnings: strs, error: str,
}, ['ok'])
const FINDING = obj({
  sev: { type: 'string', enum: ['red', 'yellow', 'nit'] }, file: str, line: num, problem: str, fix: str,
}, ['sev', 'file', 'problem', 'fix'])
const REVIEW = obj({ findings: { type: 'array', items: FINDING }, checked: str }, ['findings'])
const BLOCKER = obj({
  id: str, sev: { type: 'string', enum: ['red', 'yellow'] }, file: str, line: num,
  problem: str, fix: str, aspects: strs,
}, ['id', 'sev', 'file', 'problem', 'fix'])
const GATE = obj({
  verdict: { type: 'string', enum: ['approve', 'changes', 'reject'] },
  head: str, blocking: { type: 'array', items: BLOCKER }, reason: str,
})
const QA = obj({
  verdict: { type: 'string', enum: ['pass', 'fail'] }, head: str,
  criteria: { type: 'array', items: obj({ text: str, ok: bool, evidence: str }) },
  failures: strs, onlyInPackage: strs, widgetRestored: bool,
}, ['verdict', 'head', 'criteria', 'failures'])
const FIX = obj({ head: str, fixed: strs, refuted: strs, owner: strs, noFix: bool, checkOk: bool },
  ['head', 'noFix', 'checkOk'])
const MERGE = obj({
  ok: bool, merged: bool, sha: str, release: str, note: str, blockedBy: str, detail: str, head: str, base: str,
  overlap: strs, risky: strs, error: str,
}, ['merged'])
const REPORT = obj({ line: str })
const JUDGE = obj({
  scores: {
    type: 'array',
    items: obj({
      aspect: str, findings: num, kept: num, falsePositive: num, missed: num,
      precision: { type: ['number', 'null'] }, quality: num, value: num, note: str,
    }, ['aspect', 'findings', 'kept', 'missed', 'quality', 'value', 'note']),
  },
  summary: str,
})

// ---------- reviewers: chosen by triage (aium-review-triage, .claude/skills/aium-review/TRIAGE.md) ----------
// 'qa' is never taken: in the factory aium-qa checks the criteria.
const ASPECTS = ['guidance', 'best-practices', 'correctness', 'reliability', 'performance', 'security', 'compat', 'design']
// The minimum of TRIAGE.md, section 1: it stays even if triage forgot it.
function floorFor(files) {
  const s = new Set(['guidance'])
  const any = (re) => files.some((f) => re.test(f))
  if (any(/\/Providers\/|\/Report\.(cs|html)$|^\.github\/workflows\/|^tools\/(build_msix\.cs|msix\/)|^(PRIVACY|SECURITY)\.md$/)) s.add('security')
  if (any(/^config\.default\.json$|\/Core\/(Config|Cache|Json)\.cs$|\/Ui\/(Startup|Updates|Native)\.cs$|^tools\/msix\/|AiUsage\.csproj$|app\.manifest$/)) s.add('compat')
  if (any(/\/Core\/Refresher\.cs$|\/Providers\//)) s.add('reliability')
  return s
}
// Triage did not answer: rough rules by path.
function aspectsFor(files) {
  const s = floorFor(files)
  const any = (re) => files.some((f) => re.test(f))
  if (any(/\.(cs|ps1|mjs|js)$/)) { s.add('correctness'); s.add('best-practices') }
  if (any(/\/Ui\/|^palettes\/|^locales\/|Report\.html$/)) s.add('design')
  if (any(/\/Ui\/(Widget|WidgetWindow|Tray|Toast|TkDraw|TkText)\.cs$|\/Layouts\//)) { s.add('reliability'); s.add('performance') }
  return ASPECTS.filter((a) => s.has(a))
}

async function pickAspects(files, target) {
  let t = null
  try {
    t = await role('aium-review-triage', target + '\nAnswer in the triage format, the last line is ASPECTS:.',
      { phase: 'Gate', label: 'triage', effort: 'low' })
  } catch (e) { t = null }
  const m = typeof t === 'string' ? t.match(/^\W*ASPECTS:\s*(.+)$/m) : null
  if (!m) {
    log('Triage did not answer: aspects by the fallback rules')
    return aspectsFor(files)
  }
  const s = new Set(m[1].split(',').map((x) => x.replace(/[^a-z-]/g, '')).filter((a) => ASPECTS.includes(a)))
  const floor = [...floorFor(files)].filter((a) => !s.has(a))
  floor.forEach((a) => s.add(a))
  if (floor.length) log('Triage: added the required ' + floor.join(', '))
  return ASPECTS.filter((a) => s.has(a))
}

// ---------- calls ----------
async function role(name, prompt, opts) {
  const o = Object.assign({ label: name }, opts || {})
  try {
    return await agent(CTX + '\n\n' + prompt, Object.assign({}, o, { agentType: name }))
  } catch (e) {
    log(`${name}: the agent type is not available in this session, the role comes from the file`)
    return await agent(
      `Your role is ${REPO}/.claude/agents/${name}.md (the body after the frontmatter). Read it and follow it exactly.\n\n` +
      CTX + '\n\n' + prompt, o)
  }
}

function script(cmd, extra, schema, phaseName) {
  return agent(
    `Run exactly one command through Bash, with a timeout of 600000 ms, and do nothing else, fix nothing:\n` +
    `${F} ${cmd} ${SLUG}${extra ? ' ' + extra : ''}\n` +
    `Stdout is one line of JSON. Return its fields unchanged. ` +
    `Stdout is not JSON -> ok=false, merged=false, error = the first 500 characters of the output.`,
    { label: 'script:' + cmd, phase: phaseName, effort: 'low', schema })
}

// the dispatcher keeps it in <run>/result.json: whatever the next command needs is here
const result = { slug: SLUG, task: A.task, card: A.card || '', approved: !!A.approved, planReview: PLAN_REVIEW, built: BUILT, rounds: 0, run: RUN }
// the record of the run, for the judge of the reviewers
const reviewLog = [], gateLog = [], fixLog = [], qaLog = []

async function finish(status, text, extra) {
  Object.assign(result, extra || {}, { status, text })
  if (A.learning && reviewLog.length) {
    phase('Scores')
    const j = await role('aium-judge',
      `Outcome: ${status}: ${text}\nDate: ${A.date || ''}, rounds: ${result.rounds}\n` +
      `Findings of the reviewers by round (JSON): ${JSON.stringify(reviewLog)}\n` +
      `Verdicts of the gate (JSON): ${JSON.stringify(gateLog)}\n` +
      `Fixes (JSON): ${JSON.stringify(fixLog)}\nQA (JSON): ${JSON.stringify(qaLog)}\n` +
      `Files: ${RUN}/gate.md, ${RUN}/qa.md, ${RUN}/fix-*.md. Write ${RUN}/scores.json and ${RUN}/scores.md.`,
      { schema: JUDGE, phase: 'Scores' })
    if (j) {
      result.scores = j.scores
      log('Reviewers: ' + j.summary)
    }
  }
  phase('Report')
  const rep = await role('aium-reporter',
    `State of the run: ${status}\nOutcome: ${text}\nTask: ${A.task}\n` +
    `Title: ${result.title || '-'}\nTrello card: ${A.card || 'none'}\n` +
    `Details (JSON): ${JSON.stringify(extra || {})}`,
    { schema: REPORT, phase: 'Report', effort: 'low' })
  result.line = rep ? rep.line : text
  return result
}

// ---------- 1. analysis ----------
let spec = A.spec || null
if (!spec) {
  phase('Analysis')
  spec = await role('aium-analyst',
    `The owner's task:\n${A.task}\n` + (A.card ? `Trello card: ${A.card}\n` : '') +
    `\nGather the facts -> ${RUN}/research.md; write the specification ${RUN}/spec.md and the fields of the reply.`,
    { schema: SPEC, phase: 'Analysis' })
  if (!spec) return finish('failed', 'the analyst did not answer')
  result.title = spec.title
  if (spec.blocked) return finish('owner', spec.blocked, { at: 'analyst' })
  log(`Specification: ${spec.title}, ${spec.size}, ${spec.bump}, criteria: ${spec.acceptance.length}` +
    (spec.risky ? `, risky: ${spec.riskReason || 'yes'}` : '') +
    ((spec.dirtyOverlap || []).length ? `, uncommitted in the main tree: ${spec.dirtyOverlap.join(', ')}` : ''))
  for (const i of (spec.insights || []).slice(0, 3)) log('Found: ' + i)
}
result.title = spec.title
result.spec = spec
result.bump = spec.bump || 'patch'

// ---------- 2. plan ----------
let plan = A.plan && (A.plan.steps || []).length ? A.plan : null
const mayAsk = STAGE === 'plan' || (STAGE === 'all' && (PLAN_REVIEW === 'always' || (PLAN_REVIEW === 'risky' && !!spec.risky)))
// a small task that nobody has to approve: the specification is the plan
const noPlan = !plan && (BUILT || STAGE === 'build' || (spec.size === 'S' && !mayAsk && !A.planNotes))
if (noPlan) plan = { approach: 'by the specification', steps: [], needsDesign: !!spec.needsDesign, size: spec.size, blocked: '' }
if (!plan) {
  phase('Plan')
  plan = await role('aium-planner',
    `Specification: ${RUN}/spec.md\n` +
    (A.planNotes ? `The owner's edits to the plan: ${A.planNotes}\n` : '') +
    `Write the plan: ${RUN}/plan.md and the fields of the reply.`,
    { schema: PLAN, phase: 'Plan' })
  if (!plan) return finish('failed', 'the planner did not answer')
  if (plan.blocked) return finish('owner', plan.blocked, { at: 'planner' })
  log(`Plan: ${plan.steps.length} steps, ${plan.size}` + (plan.needsDesign ? ', with design' : ''))
}
result.plan = noPlan ? null : plan

if (mayAsk) {
  return finish('plan-review',
    `The plan waits for approval: ${plan.steps.length} steps, ${plan.size}. ${RUN}/plan.md; approve: /aium-factory go ${SLUG}`,
    { at: 'plan' })
}
const PLAN_REF = (noPlan ? 'No plan: a small task, follow the specification' : `Plan: ${RUN}/plan.md`) +
  (STAGE === 'build' && !noPlan ? ', approved by the owner' : '') +
  (A.planNotes ? `. The owner's edits: ${A.planNotes}` : '')

// ---------- 3. design ----------
let design = null
if (plan.needsDesign && !BUILT) {
  phase('Design')
  design = await role('aium-designer',
    `Specification: ${RUN}/spec.md. ${PLAN_REF}.` +
    (plan.designAsk ? `\nTo decide: ${plan.designAsk}` : '') +
    `\nWrite the design decision to ${RUN}/design.md.`,
    { schema: DESIGN, phase: 'Design' })
  if (design) log('Design: ' + String(design.summary).slice(0, 200))
  else log('The designer did not answer: the developer follows the specification')
}

// ---------- 4. development ----------
let notes = ''
if (!BUILT) {
  phase('Development')
  const dev = await role('aium-dev',
    `Specification: ${RUN}/spec.md\n${PLAN_REF}` + (design ? `\nDesign: ${RUN}/design.md` : '') +
    `\nImplement it in the worktree, commit to factory/${SLUG}, check is green. ` +
    `Deviate from the plan only with a reason, in notes.`,
    { schema: DEV, phase: 'Development' })
  if (!dev) return finish('failed', 'the developer did not answer')
  if (dev.blocked) return finish('owner', dev.blocked, { at: 'dev' })
  log(`Development: ${(dev.files || []).length} files, head ${String(dev.head).slice(0, 8)}`)
  notes = dev.notes || ''
  result.built = true
}

// ---------- 5-7. gate || QA <-> fix ----------
let reviewed = false // was there at least one full review
let check = null
let resolved = null  // files of a conflict the fixer resolved: the review has to look there

// null: green. Otherwise the result of the run.
async function converge() {
  let prev = null      // blockers of the previous round
  let open = []        // findings of the gate and QA that no review has confirmed as closed yet
  let lastCount = null // how many the last review left
  for (let round = 1; ; round++) {
    result.rounds++
    phase('Gate')
    check = await script('check', '', CHECK, 'Gate')
    if (!check || check.error) return finish('failed', 'check did not run: ' + (check ? check.error : 'no answer'))
    result.head = check.head || ''
    const files = check.files || []

    let qa = null
    let blockers = []
    if (!check.ok) {
      // red check: no point in spending a review and QA
      blockers = (check.failures || []).map((f, i) => ({ id: 'C' + (i + 1), sev: 'red', file: 'check', problem: f, fix: 'make check green', aspects: [] }))
      log(`Round ${round}: red check: ${(check.failures || []).join('; ')}`)
    } else {
      const base = check.base || 'main'
      const again = open.length
        ? `\nRound ${round}. Open blockers: ${JSON.stringify(open)}. Check whether they are closed, and the changes after them. No new nits.`
        : ''
      const scope =
        `Under review: ${base}...factory/${SLUG} (git -C ${REPO} diff ${base}...factory/${SLUG}). ` +
        `Read the files in the worktree ${WT}. Changed: ${files.join(', ')}.\n` +
        ((check.warnings || []).length ? `Warnings of check: ${check.warnings.join('; ')}.\n` : '') +
        (resolved ? `The branch was rebased by hand, conflicts in: ${resolved.join(', ') || 'see git log'}. Nothing of the release may be lost there.\n` : '') +
        `Specification: ${RUN}/spec.md. The owner's decisions: ${REPO}/.local/reviews/decisions.md.`
      const target = scope + again + `\nReturn the findings by the schema. None is a normal result.`
      const floor = floorFor(files)
      const aspects = !reviewed
        ? await pickAspects(files, scope)
        : ASPECTS.filter((a) => floor.has(a) || (resolved && a === 'correctness') || open.some((b) => (b.aspects || []).includes(a)))
      // only documents: nothing to run, the gate compares them with the specification
      const docs = files.length > 0 && files.every((f) => /\.md$/.test(f))
      log(`Round ${round}: review ${aspects.join(', ')}` + (docs ? ', only documents: no QA' : ' || QA'))

      const ask = (list) => parallel(list.map((a) => () =>
        role('aium-review-' + a, target, { schema: REVIEW, phase: 'Gate', label: 'review:' + a })
          .then((r) => (r ? { aspect: a, findings: r.findings || [], checked: r.checked || '' } : null))))
      const review = async () => {
        const first = (await ask(aspects)).filter(Boolean)
        const silent = aspects.filter((a) => !first.some((r) => r.aspect === a))
        return silent.length ? first.concat((await ask(silent)).filter(Boolean)) : first
      }
      const test = async () => docs
        ? { verdict: 'pass', head: check.head, criteria: [], failures: [] }
        : role('aium-qa',
          `Check the acceptance criteria on the branch factory/${SLUG} (head ${check.head}, base ${base}). ` +
          (check.visible === false ? 'Nothing the widget runs or shows has changed: prove the criteria by commands, without `factory.ps1 run`. ' : '') +
          (notes ? `Notes of the developer: ${notes}\n` : '') +
          (again ? `Earlier failures are in ${RUN}/qa.md: check them first.\n` : '') +
          `Write ${RUN}/qa.md.`,
          { schema: QA, phase: 'QA' })
      const [got, qaRes] = await Promise.all([review(), test()])
      qa = qaRes
      got.forEach((r) => reviewLog.push({ round, aspect: r.aspect, findings: r.findings }))
      if (!qa) return finish('failed', 'QA did not answer; make sure the installed widget runs: factory.ps1 restore', { round })
      if (qa.widgetRestored === false) log('QA: the installed widget did not come back, run factory.ps1 restore')
      result.onlyInPackage = qa.onlyInPackage || []
      qaLog.push({ round, verdict: qa.verdict, failures: qa.failures || [] })
      const silent = aspects.filter((a) => !got.some((r) => r.aspect === a))
      if (silent.some((a) => floor.has(a))) return finish('failed', 'no answer from the required reviewers: ' + silent.join(', '), { round })
      if (silent.length) log('No answer from: ' + silent.join(', '))

      const gate = await role('aium-gate',
        `Round ${round}. check: ${RUN}/check.json (ok, head ${check.head}).\n` +
        `Findings of the reviewers (JSON): ${JSON.stringify(got)}\n` +
        (docs ? 'QA: not needed, only documents changed; check every criterion of the specification yourself.\n' : `QA: ${qa.verdict}; ${RUN}/qa.md\n`) +
        (open.length ? `Blockers not yet confirmed as closed (JSON): ${JSON.stringify(open)}\n` : '') +
        `Give the verdict, write ${RUN}/gate.md.`,
        { schema: GATE, phase: 'Gate' })
      if (!gate) return finish('failed', 'the gate did not answer', { round })
      gateLog.push({ round, verdict: gate.verdict, reason: gate.reason, blocking: gate.blocking })
      reviewed = true
      log(`Gate: ${gate.verdict}, blockers: ${gate.blocking.length}; QA: ${qa.verdict}`)

      if (gate.verdict === 'approve' && qa.verdict === 'pass') { resolved = null; return null }
      if (gate.verdict === 'reject') return finish('owner', 'The gate rejected it: ' + gate.reason, { at: 'gate', round })
      blockers = gate.blocking.concat(qa.verdict === 'fail'
        ? (qa.failures || []).map((f, i) => ({ id: 'Q' + (i + 1), sev: 'red', file: 'qa', problem: f, fix: `see ${RUN}/qa.md`, aspects: [] }))
        : [])
      if (!blockers.length) return finish('owner', `The gate says ${gate.verdict}, QA ${qa.verdict}, but neither names a blocker: ${gate.reason}`, { at: 'gate', round })
    }

    if (round >= MAX_ROUNDS) {
      return finish('owner', `Not converged in ${MAX_ROUNDS} rounds: ${blockers.length} blockers (${RUN}/gate.md, qa.md)`, { at: 'rounds', round })
    }
    if (check.ok) {
      if (lastCount !== null && blockers.length >= lastCount) {
        return finish('owner', `Not converging: blockers ${lastCount} -> ${blockers.length} (${RUN}/gate.md)`, { at: 'converge', round })
      }
      lastCount = blockers.length
      open = blockers
    }

    phase('Fix')
    const fix = await role('aium-fixer',
      `Round ${round}. Blockers (JSON): ${JSON.stringify(blockers)}\n` +
      (!check.ok && open.length ? `Worked on in an earlier round, not reviewed since; do not undo: ${JSON.stringify(open)}\n` : '') +
      `Gate: ${RUN}/gate.md; QA: ${RUN}/qa.md\nWrite ${RUN}/fix-${result.rounds}.md.\n` +
      `First \`git -C ${WT} status --porcelain\`: uncommitted edits are from an interrupted fixer; check them against the blockers and finish them. ` +
      `Absolute paths in every command, or \`cd ${WT}\` in the same call.`,
      { schema: FIX, phase: 'Fix' })
    if (!fix) return finish('failed', 'the fixer did not answer', { round })
    fixLog.push({ round, fixed: fix.fixed || [], refuted: fix.refuted || [], owner: fix.owner || [], noFix: fix.noFix })
    if (fix.noFix) {
      return finish('owner', 'The fixer closed no blocker: ' +
        [].concat(fix.owner || [], fix.refuted || []).join('; '), { at: 'fix', round })
    }
    log(`Fix ${round}: closed ${(fix.fixed || []).length}, wrong findings ${(fix.refuted || []).length}, for the owner ${(fix.owner || []).length}`)
  }
}

// The script never resolves a conflict; the fixer does, in the worktree, and the gate looks again. null: resolved.
async function resolveConflict(base, files) {
  phase('Fix')
  const fix = await role('aium-fixer',
    `The branch does not rebase on ${base}` + ((files || []).length ? `, conflicts in: ${files.join(', ')}` : '') + `.\n` +
    `Resolve it as in "A conflict with the release" of your role. Write ${RUN}/fix-rebase.md.`,
    { schema: FIX, phase: 'Fix', label: 'fixer:rebase' })
  if (!fix) return finish('failed', 'the fixer did not answer', { at: 'rebase', base, overlap: files || [] })
  if (fix.noFix) {
    return finish('owner', `The branch and ${base} contradict each other: ` + [].concat(fix.owner || [], fix.refuted || []).join('; '),
      { at: 'rebase', base, overlap: files || [] })
  }
  resolved = files || []
  log(`Rebased on ${base}, conflicts resolved: ${resolved.join(', ')}`)
  return null
}

if (STAGE === 'rebase') {
  const stop = await resolveConflict(A.base || 'the open release branch', A.overlap)
  if (stop) return stop
}

const bump = result.bump
let m = null
for (let attempt = 1; ; attempt++) {
  const stop = await converge()
  if (stop) return stop

  // ---------- 8. merge ----------
  phase('Merge')
  const head = String(check.head || '').slice(0, 12)
  if (((check.risky || []).length > 0 || spec.risky) && !A.approved) {
    return finish('owner-merge',
      `Green (gate, QA), but risky: merge after the owner's yes: /aium-factory merge ${SLUG}`,
      { head, bump, risky: check.risky || [], riskReason: spec.riskReason || '' })
  }
  m = await script('merge', `-Head ${head} -Bump ${bump}` + (A.approved ? ' -Approved' : ''), MERGE, 'Merge')
  if (!m) return finish('failed', 'merge: no answer', { head, bump })
  if (m.merged) break
  // the release moved meanwhile: once more through the gate, then it is the owner's
  if (attempt === 1 && (m.blockedBy === 'conflict' || m.blockedBy === 'checks')) {
    log(`Merge: ${m.blockedBy}: ${m.detail || ''}`)
    if (m.blockedBy === 'conflict') {
      const stuck = await resolveConflict(m.base || check.base, m.overlap)
      if (stuck) return stuck
    }
    continue
  }
  return finish('blocked', `Merge: ${m.blockedBy || m.error}: ${m.detail || ''}` +
    ((m.overlap || []).length ? ` (${m.overlap.join(', ')})` : ''),
    { blockedBy: m.blockedBy || 'error', overlap: m.overlap || [], base: m.base || '', head: m.head || head, bump })
}

// ---------- 9. report ----------
return finish('merged', `Merged into ${m.release}, ${m.sha}, not pushed` + (m.note ? `. ${m.note}` : ''),
  { sha: m.sha, release: m.release, note: m.note || '', files: check.files || [], onlyInPackage: result.onlyInPackage || [] })
