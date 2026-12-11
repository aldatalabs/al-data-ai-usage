#!/usr/bin/env node
// The journal of /aium-review. Fields: DATA.md next to this file.
//   node .claude/skills/aium-review/log.mjs append [file]   a JSON object, an array or JSONL (file or stdin)
//   node .claude/skills/aium-review/log.mjs stats [days]    summary by aspect, triage, rounds
//   node .claude/skills/aium-review/log.mjs export [days]   all records as one JSON, data for a dashboard
// Journal: .local/reviews/runs.jsonl (REVIEW_LOG overrides it).
// Factory scores (.local/factory/*/scores.json) are read as aspect records with source "factory".
import { readFileSync, appendFileSync, existsSync, mkdirSync, readdirSync } from 'node:fs'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const REPO = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..', '..')
const LOG = process.env.REVIEW_LOG || join(REPO, '.local', 'reviews', 'runs.jsonl')
const FACTORY = process.env.FACTORY_DIR || join(REPO, '.local', 'factory')
const V = 1
const ASPECTS = ['guidance', 'best-practices', 'correctness', 'reliability', 'performance',
  'security', 'compat', 'design', 'qa']
const REQUIRED = {
  run: ['run', 'target', 'round', 'triage', 'verdict', 'counts'],
  aspect: ['run', 'aspect', 'findings', 'kept', 'false'],
  decision: ['run', 'finding', 'decision'],
}

function parse(text) {
  const t = text.replace(/^﻿/, '').trim()
  if (!t) return []
  if (t.startsWith('[')) return JSON.parse(t)
  try { return [JSON.parse(t)] } catch { /* JSONL */ }
  return t.split(/\r?\n/).filter((l) => l.trim()).map((l) => JSON.parse(l))
}

function append(src) {
  const items = parse(readFileSync(src || 0, 'utf8'))
  const now = new Date().toISOString()
  const errs = []
  const out = items.map((r, i) => {
    const req = REQUIRED[r.kind]
    if (!req) { errs.push(`#${i}: kind is run | aspect | decision`); return null }
    for (const k of req) if (r[k] === undefined) errs.push(`#${i} ${r.kind}: no field ${k}`)
    if (r.kind === 'aspect' && !ASPECTS.includes(r.aspect)) errs.push(`#${i}: unknown aspect ${r.aspect}`)
    if (r.kind === 'decision' && !['rejected', 'fixed'].includes(r.decision)) errs.push(`#${i}: decision is rejected | fixed`)
    return { v: V, source: 'aium-review', ts: now, date: now.slice(0, 10), ...r }
  })
  if (errs.length) { console.error(errs.join('\n')); process.exit(1) }
  if (!out.length) { console.error('nothing to append'); process.exit(1) }
  mkdirSync(dirname(LOG), { recursive: true })
  appendFileSync(LOG, out.map((r) => JSON.stringify(r)).join('\n') + '\n', 'utf8')
  console.log(`+${out.length} -> ${LOG}`)
}

function load(days) {
  const since = days ? new Date(Date.now() - days * 864e5).toISOString().slice(0, 10) : ''
  const rows = existsSync(LOG) ? parse(readFileSync(LOG, 'utf8')) : []
  if (existsSync(FACTORY)) {
    for (const d of readdirSync(FACTORY, { withFileTypes: true })) {
      const f = join(FACTORY, d.name, 'scores.json')
      if (!d.isDirectory() || !existsSync(f)) continue
      try {
        for (const s of [].concat(parse(readFileSync(f, 'utf8'))).flat()) {
          rows.push({ v: V, kind: 'aspect', source: 'factory', run: s.slug || d.name, ...s })
        }
      } catch { console.error(`skipped, not readable: ${f}`) }
    }
  }
  return rows.filter((r) => !since || (r.date || '') >= since)
}

const pct = (a, b) => (b ? Math.round((100 * a) / b) + '%' : '-')
const pad = (s, n) => String(s).padEnd(n)

function stats(days) {
  const rows = load(days)
  const runs = rows.filter((r) => r.kind === 'run')
  const asp = rows.filter((r) => r.kind === 'aspect')
  const dec = rows.filter((r) => r.kind === 'decision')
  const by = {}
  for (const a of ASPECTS) by[a] = { runs: 0, picked: 0, findings: 0, kept: 0, false: 0, rejected: 0, missed: 0 }
  for (const r of asp) {
    const s = by[r.aspect]
    if (!s) continue
    s.runs++
    for (const k of ['findings', 'kept', 'false', 'missed']) s[k] += r[k] || 0
  }
  for (const d of dec) if (d.decision === 'rejected' && by[d.aspect]) by[d.aspect].rejected++
  for (const r of runs) for (const a of (r.triage && r.triage.picked) || []) if (by[a]) by[a].picked++
  const prec = (s) => (s.findings ? (s.kept - s.rejected) / s.findings : 2)
  const order = ASPECTS.filter((a) => by[a].runs || by[a].picked).sort((a, b) => prec(by[a]) - prec(by[b]))

  console.log(`Reviews, ${days} days: ${runs.length} runs of /aium-review, ` +
    `${asp.filter((r) => r.source === 'factory').length} factory records`)
  console.log(pad('Aspect', 16) + pad('Runs', 8) + pad('Findings', 10) + pad('Precision', 11) + pad('Rejected', 10) + 'Missed')
  for (const a of order) {
    const s = by[a]
    console.log(pad(a, 16) + pad(s.runs, 8) + pad(s.findings, 10) + pad(pct(s.kept - s.rejected, s.findings), 11) +
      pad(s.false + s.rejected, 10) + s.missed)
  }
  if (!runs.length) return
  const avg = runs.reduce((n, r) => n + ((r.triage && r.triage.picked) || []).length, 0) / runs.length
  const modes = {}
  for (const r of runs) { const m = (r.triage && r.triage.mode) || '?'; modes[m] = (modes[m] || 0) + 1 }
  const sum = (k) => runs.reduce((n, r) => n + ((r.counts && r.counts[k]) || 0), 0)
  console.log(`Triage: ${avg.toFixed(1)} of ${ASPECTS.length} on average; modes ${JSON.stringify(modes)}`)
  console.log(`Rounds: at most ${Math.max(...runs.map((r) => r.round || 1))}; not converged ${runs.filter((r) => r.converged === false).length}`)
  console.log(`Verified findings: red ${sum('red')}, yellow ${sum('yellow')}; owner's decisions ${dec.length}`)
}

function exportAll(days) {
  const rows = load(days)
  const pick = (k) => rows.filter((r) => r.kind === k)
  console.log(JSON.stringify({
    generated: new Date().toISOString(), days: days || null, aspects: ASPECTS,
    runs: pick('run'), aspectRows: pick('aspect'), decisions: pick('decision'),
  }, null, 1))
}

const [cmd, arg] = process.argv.slice(2)
const days = arg && /^\d+$/.test(arg) ? Number(arg) : 0
if (cmd === 'append') append(arg)
else if (cmd === 'stats') stats(days || 30)
else if (cmd === 'export') exportAll(days)
else { console.error('append [file] | stats [days] | export [days]'); process.exit(2) }
