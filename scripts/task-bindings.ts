/** Offline observations of assistant choices, program dispatches and current catalog candidates. */
import type { SessionEvent } from '@deepseek-ai/dsh-session'
import type { contributionGraph, ContributionId } from './contribution-model.ts'
import type { TaskObservation, TaskRef } from './task-observation.ts'

type Catalog = ReturnType<typeof contributionGraph>
type Header = { seq: number; provider: string; model: string; declarations: { names: string[]; source: string } | undefined }
type Request = { seq: number; blockIndex: number; name: string; callId: string; header: Header | undefined; step: TaskRef | undefined }

/**
 * Match local requests, calls and results within one Session.
 * @param turn - Recorded turn.
 * @param step - Step within that turn.
 * @param id - Assistant tool call ID.
 * @returns A key scoped to the recorded step.
 */
export function requestKey(turn: number, step: number, id: string): string {
  return JSON.stringify([turn, step, id])
}

/**
 * Index direct definitions and configured aliases separately. A name never selects a registration.
 * @param catalog - Current workspace contribution definitions and links.
 * @param query - Optional exact identity, package, key or public entry to reverse lookup.
 * @returns Candidate lookup and a subject filter for reverse queries.
 */
export function bindingCatalog(catalog: Catalog, query?: string) {
  const tools = catalog.definitions.filter(item => item.kind === 'tool')
  const entries = Map.groupBy(tools, item => item.key)
  const aliases = catalog.relations.filter(edge => edge.relation === 'exposes')
  const matches = new Set(catalog.definitions.filter(item =>
    [item.id, item.key, item.owner].some(value => value === query)).map(item => item.id))
  for (const edge of aliases) if (edge.publicName === query) matches.add(edge.from)
  if (query !== undefined && !matches.size) throw new Error(`Unknown contribution: ${query}`)
  if (query !== undefined && !tools.some(item => matches.has(item.id))
    && !aliases.some(edge => matches.has(edge.from)) && !matches.has('agent-loop:model-use:turn')) {
    throw new Error('Offline bindings cover tools, public tool entries and agent-loop:model-use:turn')
  }
  return {
    candidates(name: string) {
      const direct = entries.get(name)?.map(item => item.id) ?? []
      const exposures = aliases.filter(edge => edge.publicName === name)
        .map(edge => ({ entry: edge.from, target: edge.to, provider: edge.providerName }))
      return { direct, exposures }
    },
    accepts(ids: ContributionId[]) {
      return query === undefined || ids.some(id => matches.has(id))
    },
  }
}

/**
 * Match only explicit assistant tool blocks and exact call identities within the same local step.
 * @param graph - Full observation before trace filters.
 * @param events - Complete decoded Session.
 * @param catalog - Names and optional reverse filter.
 * @param pin - Fixture-specific fallback for projected headers.
 * @param selection - Visible subjects after task tracing or responsibility filters.
 * @returns Evidence rows with unresolved definition and registration identity preserved.
 */
export function taskBindings(
  graph: TaskObservation, events: readonly SessionEvent[], catalog: ReturnType<typeof bindingCatalog>,
  pin?: (ordinal: number) => Header['declarations'], selection: TaskObservation = graph,
) {
  const own = events.slice(graph.inheritedEventCount)
  const selected = new Set(selection.nodes.map(node => node.ref))
  const linked = Map.groupBy(graph.edges.filter(edge =>
    edge.relation === 'started' || edge.relation === 'presented'), edge => edge.from)
  const bySeq = new Map<number, SessionEvent>(own.map(event => [event.seq, event]))
  const steps = new Map<number, TaskRef>()
  const parents = Map.groupBy(graph.edges.filter(edge =>
    edge.relation === 'invoked' || edge.relation === 'dispatched' || edge.relation === 'entered'
    || edge.relation === 'admitted' || edge.relation === 'revised'), edge => edge.to)
  function contextOf(subject: TaskRef): TaskRef[] {
    const refs = new Set([subject])
    for (const ref of refs) {
      for (const edge of parents.get(ref) ?? []) refs.add(edge.from)
    }
    refs.delete(subject)
    return [...refs]
  }
  for (const node of graph.nodes) {
    if (node.kind !== 'step') continue
    for (const evidence of node.evidence) if (evidence.event === 'step/start') steps.set(evidence.seq, node.ref)
  }
  let header: Header | undefined
  let ordinal = events.slice(0, graph.inheritedEventCount).filter(event => event.type === 'request/header').length
  let step: TaskRef | undefined
  const requests: Request[] = []
  const attempts = []
  const requested = new Map<string, Request[]>()
  const callHeaders = new Map<number, Header>()
  const calls = Map.groupBy(own.filter(e => e.type === 'tool/call'),
    e => requestKey(e.data.turn, e.data.step, e.data.callId))
  for (const event of own) {
    if (event.type === 'step/start') step = steps.get(event.seq)
    if (event.type === 'step/end' || event.type === 'turn/end') step = undefined
    if (event.type === 'request/header') {
      const { config, tools } = event.data.header
      const declarations = tools ? { names: tools.map(tool => tool.name), source: 'inline' } : pin?.(ordinal)
      header = { seq: event.seq, provider: config.provider, model: config.model, declarations }
      ordinal++
    }
    if (header && (event.type === 'tool/call' || event.type === 'tool/ptc-dispatch-start')) callHeaders.set(event.seq, header)
    if (event.type !== 'assistant/attempt' && !(event.type === 'assistant/message' && event.surfaceOp === 'append')) continue
    const { turn, step: number } = event.data
    if ((selection === graph || (step && selected.has(step))) && catalog.accepts(['agent-loop:model-use:turn'])) {
      attempts.push({ seq: event.seq, event: event.type, turn, step: number, subject: step,
        context: step ? contextOf(step) : [], candidate: 'agent-loop:model-use:turn',
        header: header?.seq, provider: header?.provider, model: header?.model, registration: null })
    }
    if (event.type !== 'assistant/message') continue
    for (const [blockIndex, block] of event.data.message.content.entries()) {
      if (block.type !== 'tool-call') continue
      const key = requestKey(turn, number, block.id)
      const request = { seq: event.seq, blockIndex, name: block.name, callId: block.id, header, step }
      requests.push(request)
      const group = requested.get(key) ?? []
      group.push(request)
      requested.set(key, group)
    }
  }

  const matched = new Set<Request>()
  function describe(name: string, context?: Header) {
    const { direct, exposures } = catalog.candidates(name)
    const ids = new Set([...direct, ...exposures.map(item => item.target)])
    const accepted = catalog.accepts([...ids, ...exposures.map(item => item.entry)])
    const declarations = context?.declarations
    return {
      accepted, name, direct, exposures, selectedDefinition: null, registration: null,
      gap: ids.size === 0 ? 'no-candidate' : ids.size > 1 ? 'ambiguous' : 'unconfirmed',
      header: context?.seq, provider: context?.provider, model: context?.model,
      declarationSource: declarations?.source, listedAtRoot: declarations?.names.includes(name) ?? null,
    }
  }
  const bindings = []
  for (const node of graph.nodes) {
    if (node.kind !== 'call' && node.kind !== 'dispatch') continue
    const start = node.evidence[0]
    const event = start && bySeq.get(start.seq)
    if (event?.type !== 'tool/call' && event?.type !== 'tool/ptc-dispatch-start') continue
    const targets = linked.get(node.ref)?.map(edge => edge.to) ?? []
    let request: Request | undefined
    if (event.type === 'tool/call') {
      const { turn, step, callId, name } = event.data
      const key = requestKey(turn, step, callId)
      const group = requested.get(key)
      const candidate = group?.[0]
      if (group?.length === 1 && candidate && candidate.seq < event.seq && candidate.name === name && calls.get(key)?.length === 1) {
        request = candidate
        matched.add(candidate)
      }
    }
    if (!selected.has(node.ref) && !targets.some(ref => selected.has(ref))) continue
    const { accepted, ...entry } = describe(node.label, request ? request.header : callHeaders.get(event.seq))
    if (!accepted) continue
    const end = node.lifecycle.phase === 'settled' ? node.lifecycle.history.at(-1) : undefined
    const result = end && bySeq.get(end.seq)
    const error = result?.type === 'tool/result' || result?.type === 'tool/ptc-dispatch' ? result.data.error?.code : undefined
    const program = event.type === 'tool/ptc-dispatch-start'
      ? { rootCallId: event.data.rootCallId, parentCallId: event.data.parentCallId } : undefined
    bindings.push({ ...entry, subject: node.ref, context: contextOf(node.ref), targets, seq: event.seq, callId: node.key,
      origin: program ? 'program' : request ? 'assistant' : 'unattributed', requestSeq: request?.seq, blockIndex: request?.blockIndex,
      program, outcome: node.lifecycle.outcome, resultSeq: end?.seq, error })
  }
  for (const request of requests) {
    if (matched.has(request) || (selection !== graph && (!request.step || !selected.has(request.step)))) continue
    const { accepted, ...entry } = describe(request.name, request.header)
    if (accepted) bindings.push({ ...entry, subject: request.step, context: request.step ? contextOf(request.step) : [],
      targets: [], seq: request.seq, callId: request.callId,
      origin: 'assistant', requestSeq: request.seq, blockIndex: request.blockIndex, outcome: 'unmatched', resultSeq: undefined, error: undefined })
  }
  bindings.sort((a, b) => (a.requestSeq ?? a.seq) - (b.requestSeq ?? b.seq) || (a.blockIndex ?? 0) - (b.blockIndex ?? 0))
  return { attempts, bindings }
}
