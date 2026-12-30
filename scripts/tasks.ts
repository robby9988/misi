/** Offline task inspection over the repository's Session replay reader. */
import { createHash } from 'node:crypto'
import { globSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { parseArgs } from 'node:util'
import { parseSessionHeader, parseSessionLog } from '@deepseek-ai/dsh-llm-replay'
import retired from './retired-session-fixtures.json' with { type: 'json' }
import { observeTasks, type TaskObservation, type TaskRef } from './task-observation.ts'
import { bindingCatalog, taskBindings } from './task-bindings.ts'
import { bindingPins } from './task-binding-pins.ts'
import type { contributionGraph } from './contribution-model.ts'

const root = resolve(import.meta.dirname, '..')

function decode(text: string) {
  const { id, inheritedEventCount } = parseSessionHeader(text)
  return { id, inheritedEventCount, events: parseSessionLog(text) }
}

/**
 * Decode one complete fixture with the replay reader, retaining original event offsets.
 * @param text - Session JSONL source.
 * @returns The isolated graph for this file.
 */
export function readTaskObservation(text: string): TaskObservation {
  const { id, events, inheritedEventCount } = decode(text)
  return observeTasks(id, events, inheritedEventCount)
}

/**
 * Traverse recorded relationships in one direction, retaining only matching evidence.
 * @param graph - One Session cut.
 * @param query - Full reference or unique local key.
 * @param direction - Forward consequences or reverse origins.
 * @returns The reachable subgraph including the selected object.
 */
export function traceTasks(graph: TaskObservation, query: string, direction: 'from' | 'to'): TaskObservation {
  const exact = graph.nodes.find(node => node.ref === query)
  const matches = exact ? [exact] : graph.nodes.filter(node => node.key === query)
  const [selected] = matches
  if (!selected || matches.length !== 1) throw new Error(`Expected one reference for ${query}, found ${matches.length}. Use a full ref.`)
  const seen = new Set<TaskRef>([selected.ref])
  const outgoing = Map.groupBy(graph.edges, edge => edge[direction])
  for (const ref of seen) {
    for (const edge of outgoing.get(ref) ?? []) seen.add(direction === 'from' ? edge.to : edge.from)
  }
  return selectSubjects(graph, seen)
}

function selectSubjects(graph: TaskObservation, seen: Set<TaskRef>): TaskObservation {
  return {
    ...graph,
    nodes: graph.nodes.filter(node => seen.has(node.ref)),
    edges: graph.edges.filter(edge => seen.has(edge.from) && seen.has(edge.to)),
    gaps: graph.gaps.filter(gap => seen.has(gap.ref)),
    responsibilities: graph.responsibilities.filter(row => seen.has(row.subject)),
  }
}

/**
 * Select historical responsibilities without traversing unrelated work by the same actor.
 * @param graph - Session or directional trace to restrict.
 * @param actor - Exact actor identifier as printed in the graph.
 * @param role - Optional responsibility name.
 * @returns Only matching subjects and bindings.
 */
export function filterResponsibilities(graph: TaskObservation, actor?: string, role?: string): TaskObservation {
  const rows = graph.responsibilities.filter(row =>
    (actor === undefined || actor === row.actor) && (role === undefined || role === row.role))
  if (!rows.length) throw new Error('No matching task responsibilities. Check the actor and role in the Session graph.')
  return { ...selectSubjects(graph, new Set(rows.map(row => row.subject))), responsibilities: rows }
}

function summarize(graph: TaskObservation) {
  const nodes = (kind: string) => graph.nodes.filter(node => node.kind === kind)
  const jobs = nodes('job').filter(node => !graph.gaps.some(gap => gap.ref === node.ref && gap.reason === 'foreign-owner'))
  const roots = Map.groupBy(graph.edges.filter(edge => edge.relation === 'root-of'), edge => edge.from)
  return {
    jobs: jobs.length,
    settled: jobs.filter(job => job.state !== undefined).length,
    roots: roots.size,
    multiJobRoots: [...roots.values()].filter(group => group.length > 1).length,
    nestedJobs: graph.edges.filter(edge => edge.relation === 'started' && edge.from.startsWith('dispatch:')).length,
    workflows: nodes('workflow').length,
    members: nodes('member').length,
    rounds: nodes('round').length,
    teamTasks: nodes('team-task').length,
    revisions: nodes('task-revision').length,
    deliveries: nodes('delivery').length,
    artifacts: nodes('artifact').length,
    settledCalls: nodes('call').filter(node => node.lifecycle.phase === 'settled').length,
    settledDispatches: nodes('dispatch').filter(node => node.lifecycle.phase === 'settled').length,
    failedJobs: jobs.filter(node => node.lifecycle.outcome === 'failed').length,
    cancelledJobs: jobs.filter(node => node.lifecycle.outcome === 'cancelled').length,
    unacknowledgedJobs: jobs.filter(node => node.lifecycle.history.at(-1)?.producerReported === false).length,
    cleanupAttempts: nodes('workflow').filter(node => node.lifecycle.cleanup === 'attempted').length,
    childNotices: nodes('child').reduce((count, node) =>
      count + node.lifecycle.history.filter(item => item.delivery === 'notice-received').length, 0),
    completedGoals: nodes('goal').filter(node => node.lifecycle.objective === 'complete').length,
    recordedRoles: graph.responsibilities.filter(row => row.basis === 'recorded').length,
    controlRules: graph.responsibilities.filter(row => row.role === 'control').length,
    cleanupRules: graph.responsibilities.filter(row => row.role === 'cleanup').length,
    gaps: graph.gaps.length,
  }
}

/**
 * Audit the v4 research corpus without merging independent scenarios.
 * @param visit - Optional per-file observer after successful decoding.
 * @returns Per-file counts, totals and explicit reader failures.
 */
export function auditTaskCorpus(visit?: (file: string, graph: TaskObservation, events: ReturnType<typeof parseSessionLog>) => void) {
  const files = globSync('snapshots/**/session*.v4.jsonl', { cwd: root }).map(file => file.replaceAll('\\', '/')).sort()
  if (!files.length) throw new Error('No v4 Session fixtures found')
  const totals: Record<string, number> = {}
  const reports = []
  const rejected = []
  for (const file of files) {
    const text = readFileSync(resolve(root, file), 'utf8')
    let decoded: ReturnType<typeof decode>
    try {
      decoded = decode(text)
    } catch (error) {
      const archived = retired.find(item => item.path === file)
      const known = archived !== undefined && archived.sha256 === createHash('sha256').update(text).digest('hex')
      rejected.push({ file, retired: known, reason: error instanceof Error ? error.message : String(error) })
      continue
    }
    const graph = observeTasks(decoded.id, decoded.events, decoded.inheritedEventCount)
    visit?.(file, graph, decoded.events)
    const summary = summarize(graph)
    for (const [key, value] of Object.entries(summary)) totals[key] = (totals[key] ?? 0) + value
    reports.push({ file, ...summary })
  }
  return { scanned: files.length, decoded: reports.length, totals, rejected, reports }
}

interface BindingOptions {
  json?: boolean
  from?: string
  to?: string
  role?: string
  actor?: string
  gaps?: boolean
}

function select(graph: TaskObservation, options: BindingOptions) {
  const query = options.from ?? options.to
  const trace = query === undefined ? graph : traceTasks(graph, query, options.from !== undefined ? 'from' : 'to')
  if (options.actor === undefined && options.role === undefined) return trace
  return filterResponsibilities(trace, options.actor, options.role)
}

/**
 * Print forward task observations or reverse contribution candidates in independent Session cuts.
 * @param graph - Current workspace contribution definitions.
 * @param file - Single log, or the v4 corpus when omitted.
 * @param options - Task and output filters.
 * @param contribution - Optional contribution for reverse lookup.
 */
export function queryBindings(
  graph: ReturnType<typeof contributionGraph>, file: string | undefined, options: BindingOptions, contribution?: string,
): void {
  const catalog = bindingCatalog(graph, contribution)
  const pins = bindingPins()
  const reports: ({ file: string; session: string } & ReturnType<typeof taskBindings>)[] = []
  function visit(path: string, tasks: TaskObservation, events: ReturnType<typeof parseSessionLog>): void {
    const result = taskBindings(tasks, events, catalog, ordinal => pins(path, ordinal), select(tasks, options))
    if (options.gaps) result.attempts = []
    if (file || result.bindings.length || result.attempts.length) reports.push({ file: path, session: tasks.session, ...result })
  }
  let rejected: ReturnType<typeof auditTaskCorpus>['rejected'] = []
  if (file !== undefined) {
    const { id, events, inheritedEventCount } = decode(readFileSync(file, 'utf8'))
    visit(file, observeTasks(id, events, inheritedEventCount), events)
  } else {
    rejected = auditTaskCorpus(visit).rejected
    if (rejected.some(row => !row.retired)) process.exitCode = 1
  }
  const rows = reports.flatMap(report => report.bindings)
  const summary = {
    attempts: reports.reduce((total, report) => total + report.attempts.length, 0),
    unmatchedRequests: rows.filter(row => row.outcome === 'unmatched').length,
    recordedCalls: rows.filter(row => row.outcome !== 'unmatched').length,
    origins: Object.fromEntries([...Map.groupBy(rows, row => row.origin)].map(([key, group]) => [key, group.length])),
    gaps: Object.fromEntries([...Map.groupBy(rows, row => row.gap)].map(([key, group]) => [key, group.length])),
  }
  if (options.json) {
    console.log(JSON.stringify({ contribution, summary, reports, rejected }, null, 2))
    return
  }
  for (const report of reports) {
    console.log(report.file)
    for (const attempt of report.attempts) {
      console.log(`  #${attempt.seq} ${attempt.event} ${attempt.provider ?? '?'}/${attempt.model ?? '?'}`)
    }
    for (const row of report.bindings) {
      const aliases = row.exposures.map(entry => `${entry.entry} → ${entry.target}`)
      const candidates = [...row.direct, ...aliases].join(', ') || '—'
      const prefix = row.requestSeq === undefined || row.requestSeq === row.seq ? '' : `request #${row.requestSeq} → `
      console.log(`  ${prefix}#${row.seq} ${row.origin} ${row.name} · ${row.error ?? row.outcome} · ${row.gap} [${candidates}]`)
      if (row.targets.length) console.log(`    → ${row.targets.join(', ')}`)
      if (options.gaps) console.log(`    root declaration: ${row.listedAtRoot ?? 'unknown'} · ${row.declarationSource ?? 'no evidence'}`)
      if (contribution && row.context.length) console.log(`    context: ${row.context.join(', ')}`)
    }
  }
  for (const row of rejected) console.log(`${row.retired ? 'retired' : 'failed'} ${row.file}: ${row.reason}`)
  console.log(JSON.stringify(summary))
}

async function main(): Promise<void> {
  const { values, positionals } = parseArgs({
    allowPositionals: true,
    options: {
      json: { type: 'boolean' }, from: { type: 'string' }, to: { type: 'string' },
      actor: { type: 'string' }, role: { type: 'string' },
      bindings: { type: 'boolean' }, 'binding-gaps': { type: 'boolean' },
      feedback: { type: 'boolean' },
      inputs: { type: 'boolean' },
    },
  })
  const [file] = positionals
  const query = values.from ?? values.to
  const filtered = values.actor !== undefined || values.role !== undefined
  if (values.inputs) {
    if (!file || positionals.length !== 1 || query !== undefined || filtered || values.feedback || values.bindings || values['binding-gaps']) {
      throw new Error('Usage: pnpm tasks <session.jsonl> --inputs [--json]')
    }
    const { taskInputs, inputLines } = await import('./task-inputs.ts')
    const { id, events, inheritedEventCount } = decode(readFileSync(file, 'utf8'))
    const rows = taskInputs(events, inheritedEventCount)
    if (values.json) console.log(JSON.stringify({ session: id, rows }, null, 2))
    else {
      console.log(`Session ${id} · ${rows.length} recorded requests`)
      for (const row of rows) console.log(inputLines(row))
    }
    return
  }
  if (positionals.length > 1 || (values.from !== undefined && values.to !== undefined) || ((query !== undefined || filtered) && !file)
    || (values.feedback && (query !== undefined || filtered || values.bindings || values['binding-gaps']))) {
    throw new Error('Usage: pnpm tasks [session.jsonl [--from ref | --to ref] [--actor id] [--role role]] [--bindings | --binding-gaps | --feedback] [--json]')
  }
  if (values.feedback) {
    const { taskFeedback, feedbackLine } = await import('./task-feedback.ts')
    if (file) {
      const { id, events, inheritedEventCount } = decode(readFileSync(file, 'utf8'))
      const rows = taskFeedback(events, inheritedEventCount)
      if (values.json) console.log(JSON.stringify({ session: id, rows }, null, 2))
      else {
        console.log(`Session ${id} · ${rows.length} assistant tool requests`)
        for (const row of rows) console.log(feedbackLine(row))
      }
      return
    }
    const totals: Record<string, number> = {}
    const audit = auditTaskCorpus((_path, graph, events) => {
      for (const row of taskFeedback(events, graph.inheritedEventCount)) {
        const status = 'gap' in row ? row.gap : row.feedback
        totals[status] = (totals[status] ?? 0) + 1
      }
    })
    if (audit.rejected.some(row => !row.retired)) process.exitCode = 1
    console.log(JSON.stringify({ scanned: audit.scanned, decoded: audit.decoded, totals, rejected: audit.rejected }, null, 2))
    return
  }
  if (values.bindings || values['binding-gaps']) {
    const { collectContributions } = await import('./contributions.ts')
    queryBindings(await collectContributions(), file, { ...values, gaps: values['binding-gaps'] === true })
    return
  }
  if (!file) {
    const audit = auditTaskCorpus()
    if (values.json) console.log(JSON.stringify(audit, null, 2))
    else {
      console.log(`Decoded ${audit.decoded}/${audit.scanned} v4 recordings`)
      for (const [key, value] of Object.entries(audit.totals)) console.log(`${key}: ${value}`)
      for (const row of audit.rejected) console.log(`${row.retired ? 'retired' : 'failed'} ${row.file}: ${row.reason}`)
    }
    if (audit.rejected.some(row => !row.retired)) process.exitCode = 1
    return
  }
  const graph = readTaskObservation(readFileSync(file, 'utf8'))
  const result = select(graph, values)
  if (values.json) {
    console.log(JSON.stringify(result, null, 2))
    return
  }
  console.log(`Session ${result.session} · inherited prefix ${result.inheritedEventCount}`)
  for (const node of result.nodes) {
    const sources = node.evidence.map(item => `${item.event}@${item.seq}`).join(', ')
    console.log(`${node.ref}  ${JSON.stringify(node.key)}  ${JSON.stringify(node.label)}  ${node.state ?? ''}  [${sources}]`)
    const { history, outcome, cleanup, delivery, objective } = node.lifecycle
    if (history.length) {
      const steps = history.map(item => `${item.phase}(${item.raw})@${item.seq}`)
      console.log(`  ${steps.join(' → ')}  outcome=${outcome} cleanup=${cleanup} delivery=${delivery} objective=${objective}`)
      const last = history.at(-1)
      if (last?.producerReported !== undefined) console.log(`  cause=${last.cause} producerReported=${last.producerReported}`)
    }
  }
  for (const edge of result.edges) console.log(`${edge.from} --${edge.relation}--> ${edge.to} @${edge.evidence.seq}`)
  for (const row of result.responsibilities) {
    const rule = row.basis === 'policy' ? ` ${row.rule}` : ''
    const operations = row.role === 'control' ? ` [${row.operations.join(', ')}]` : ''
    console.log(`${row.subject}  ${row.basis} ${row.role}=${row.actor}${rule}${operations} @${row.evidence.seq}`)
  }
  for (const gap of result.gaps) console.log(`? ${gap.ref} · ${gap.relation} · ${gap.reason} @${gap.evidence.seq}`)
}

if (process.argv[1] && import.meta.filename === resolve(process.argv[1])) await main()
