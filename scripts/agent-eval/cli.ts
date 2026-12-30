/** Run the context matrix through an isolated profile or inspect a completed run. */
import { mkdirSync, mkdtempSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { parseArgs } from 'node:util'
import { caseIds, makeCase } from './cases.ts'
import { workIds } from './work.ts'
import { renderWorkReport } from './work-report.ts'
import { skillIds } from './skills.ts'
import { identity, publish, readRun, type Manifest } from './records.ts'
import { regrade, renderReport } from './report.ts'
import { evaluate, requestLimit, schedule } from './runs.ts'
import { lookupModes, type LiveOptions, type RunRow, type Sample, type Variant } from './types.ts'

const variants: Variant[] = ['A', 'B', 'C', 'D']
const samples: Sample[] = ['development', 'holdout']

function choose<T extends string>(raw: string | undefined, allowed: T[]): T[] {
  if (raw === undefined) return allowed
  return [...new Set(raw.split(','))].map((item) => {
    const match = allowed.find(value => item === value)
    if (!match) throw new Error('Expected one of ' + allowed.join(', '))
    return match
  })
}

function liveOptions(): LiveOptions {
  function required(key: string) {
    const value = process.env['AGENT_EVAL_' + key]
    if (!value) throw new Error('Missing AGENT_EVAL_' + key)
    return value
  }
  function positive(key: string) {
    const value = Number(required(key))
    if (!Number.isFinite(value) || value <= 0) throw new Error('Invalid AGENT_EVAL_' + key)
    return value
  }
  return {
    endpoint: required('ENDPOINT'), model: required('MODEL'), apiKey: required('API_KEY'),
    budget: positive('BUDGET'), inputPrice: positive('INPUT_PRICE'), outputPrice: positive('OUTPUT_PRICE'),
    maxInputTokens: positive('MAX_INPUT_TOKENS'), maxOutputTokens: positive('MAX_OUTPUT_TOKENS'),
  }
}

function report(directory: string, plan: Manifest, rows: RunRow[], name = 'report') {
  const heading = `完成记录 ${rows.length} / ${plan.cells.length} · ${plan.mode} · ${plan.model}\n\n`
  const lookup = plan.lookup ? '脚本检索方式 · ' + plan.lookup + '\n\n' : ''
  const body = plan.cells.every(cell => workIds.includes(cell.caseId))
    ? renderWorkReport(rows, plan.cells.length) : renderReport(rows)
  publish(join(directory, name + '.md'), heading + lookup + body)
  console.log(join(directory, name + '.md'))
}

async function main(): Promise<void> {
  const { values } = parseArgs({
    options: {
      lookup: { type: 'string' }, management: { type: 'string' },
      suite: { type: 'string' }, case: { type: 'string' }, variant: { type: 'string' },
      mode: { type: 'string' }, sample: { type: 'string' }, seed: { type: 'string' },
      out: { type: 'string' }, report: { type: 'string' }, resume: { type: 'string' },
      regrade: { type: 'string' }, help: { type: 'boolean' },
    },
  })
  if (values.help) {
    console.log('pnpm agent:eval --suite work [--case W01,W11] [--seed 17,41] [--management available|prompted]')
    console.log('pnpm agent:eval --suite context|preview [--management available|prompted]')
    console.log('pnpm agent:eval --suite preview --lookup exact|grouped|paired|capacity [--case T14,T15,T16,T17]')
    console.log('pnpm agent:eval --suite context|preview|skills [--case T02,T05] [--variant A,B,C,D] [--sample development,holdout] [--seed 17] [--mode scripted|live] [--out directory]')
    console.log('pnpm agent:eval --report directory | --regrade directory | --resume directory')
    return
  }
  const existing = values.report ?? values.regrade ?? values.resume
  if (existing !== undefined && (!existing || Object.keys(values).length !== 1)) {
    throw new Error('Use --report, --regrade or --resume alone with a run directory')
  }
  if (existing && !values.resume) {
    const { plan, rows } = readRun(existing)
    if (!rows.length) throw new Error('No completed records')
    if (values.report) {
      report(values.report, plan, rows)
      return
    }
    const rescored = rows.map(row => regrade(row, makeCase(row.caseId, row.sample, row.seed, plan.lookup)))
    const name = 'regrade-' + String(Date.now())
    publish(join(existing, name + '.json'), { evaluator: identity().evaluator, rows: rescored })
    report(existing, plan, rescored, name)
    return
  }
  let directory: string
  let plan: Manifest
  let rows: RunRow[] = []
  let options: LiveOptions | undefined
  const code = identity()
  if (values.resume) {
    directory = resolve(values.resume)
    const previous = readRun(directory)
    plan = previous.plan
    rows = previous.rows
    if (plan.mode !== 'scripted') throw new Error('Resuming online runs could duplicate charges')
    if (plan.evaluator !== code.evaluator || plan.profile !== code.profile || plan.revision !== code.revision || plan.diff !== code.diff) {
      throw new Error('Workspace changed since this run. Start a new run.')
    }
  } else {
    const suite = values.suite ?? 'context'
    const management = values.management
    if (management !== undefined && (suite === 'skills' || (management !== 'available' && management !== 'prompted'))) {
      throw new Error('Use --management available or prompted only with context, preview or work')
    }
    if (suite !== 'context' && suite !== 'preview' && suite !== 'skills' && suite !== 'work') throw new Error('Expected --suite context, preview, skills or work')
    const mode = values.mode ?? 'scripted'
    const lookup = lookupModes.find(item => item === values.lookup)
    if (values.lookup !== undefined && (suite !== 'preview' || mode !== 'scripted' || !lookup)) {
      throw new Error('Use --lookup exact, grouped, paired or capacity only with scripted --suite preview')
    }
    if (mode !== 'scripted' && mode !== 'live') throw new Error('Expected --mode scripted or live')
    if (mode === 'live') options = liveOptions()
    const seeds = [...new Set((values.seed ?? '17').split(',').map((raw) => {
      if (!/^\d+$/.test(raw) || !Number.isSafeInteger(Number(raw))) throw new Error('Invalid seed')
      return Number(raw)
    }))]
    const suites = { context: caseIds.slice(0, 12), preview: caseIds.slice(12), skills: skillIds, work: workIds }
    const selected = choose(values.case, suites[suite])
    const cells = schedule(selected, choose(values.sample, samples), seeds, choose(values.variant, suite === 'skills' || suite === 'work' ? ['D'] : variants))
    if (management) for (const cell of cells) cell.management = management
    plan = { version: 1, ...code, model: options?.model ?? 'scripted', mode, cells }
    if (suite === 'preview' && mode === 'scripted') plan.lookup = lookup ?? 'exact'
    const parent = resolve(values.out ?? '.dsh-report/agent-eval')
    mkdirSync(parent, { recursive: true })
    directory = mkdtempSync(join(parent, 'run-'))
    publish(join(directory, 'plan.json'), plan)
  }
  console.log(directory)
  const { runHost } = await import('./host.ts')
  const live = options ? await import('./live.ts') : undefined
  const ledger = { charged: 0n }
  for (const [index, cell] of plan.cells.entries()) {
    if (index < rows.length) continue
    const task = makeCase(cell.caseId, cell.sample, cell.seed, plan.lookup)
    const model = options && live ? live.createLiveModel(options, ledger, requestLimit(task)) : undefined
    const row = await evaluate(cell, task, runHost, model)
    publish(join(directory, String(index) + '.json'), row)
    rows.push(row)
    console.log(`${index + 1}/${plan.cells.length} ${cell.caseId} ${cell.sample} ${cell.variant} ${row.status} ${row.elapsedMs}ms`)
    if (options) {
      if (row.cost === null || ['error', 'budget', 'timeout'].includes(row.status)) break
      if (row.observation?.changes.some(path => !task.work?.writable.includes(path))) break
    }
  }
  report(directory, plan, rows)
  if (rows.length !== plan.cells.length || rows.some(row => !['passed', 'skipped'].includes(row.status))) process.exitCode = 1
}

await main()
