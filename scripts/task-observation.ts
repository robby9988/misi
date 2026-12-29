/** Read-only task identities and witnessed relationships in a single decoded Session cut. */
import type { SessionEvent } from '@deepseek-ai/dsh-session'
import { emptyLifecycle, observeMilestone, type TaskLifecycle } from './task-lifecycle.ts'
import { observeResponsibilities, type Responsibility } from './task-responsibility.ts'

type Kind = 'session' | 'step' | 'call' | 'dispatch' | 'job' | 'workflow' | 'member' | 'child'
  | 'goal' | 'goal-revision' | 'round' | 'team-task' | 'task-revision' | 'delivery' | 'artifact'
type Relation = 'invoked' | 'dispatched' | 'started' | 'root-of' | 'participated' | 'child' | 'cataloged'
  | 'revised' | 'admitted' | 'entered' | 'blocked-by' | 'assigned-to' | 'presented' | 'included'

/** Encoded Session, kind and domain keys scoped to one source artifact. */
export type TaskRef = `${Kind}:${string}`

interface Evidence {
  seq: number
  event: string
}

interface Node {
  ref: TaskRef
  kind: Kind
  key: string
  label: string
  state?: string
  lifecycle: TaskLifecycle
  evidence: Evidence[]
}

interface Edge {
  from: TaskRef
  relation: Relation
  to: TaskRef
  evidence: Evidence
}

interface Gap {
  ref: TaskRef
  relation: Relation | 'settlement' | 'origin'
  reason: 'missing' | 'ambiguous' | 'foreign-owner' | 'out-of-order' | 'unrecorded'
  evidence: Evidence
}

/** An observation covers a single source. Equal Session IDs in separate fixtures remain independent. */
export interface TaskObservation {
  session: string
  inheritedEventCount: number
  nodes: Node[]
  edges: Edge[]
  gaps: Gap[]
  responsibilities: Responsibility[]
}

function evidence(event: SessionEvent): Evidence {
  return { seq: event.seq, event: event.type }
}

/**
 * Describe domain objects from a decoded Session, excluding inherited history.
 * @param session - Owning Session identity.
 * @param events - Complete event array in log order.
 * @param inheritedEventCount - Exact prefix length from the owning reader.
 * @returns Observed objects, directed relationships and unresolved references.
 */
export function observeTasks(session: string, events: readonly SessionEvent[], inheritedEventCount: number): TaskObservation {
  const nodes = new Map<TaskRef, Node>()
  const edges: Edge[] = []
  const gaps: Gap[] = []
  const own = events.slice(inheritedEventCount)
  function node(kind: Kind, key: string, event: SessionEvent, label: string, ...scope: (number | string)[]): TaskRef {
    const ref: TaskRef = `${kind}:${[session, ...scope, key].map(encodeURIComponent).join('/')}`
    const existing = nodes.get(ref)
    if (existing) existing.evidence.push(evidence(event))
    else nodes.set(ref, { ref, kind, key, label, lifecycle: emptyLifecycle(), evidence: [evidence(event)] })
    return ref
  }
  function recorded(ref: TaskRef): Node {
    const item = nodes.get(ref)
    if (!item) throw new Error(`Unregistered task reference: ${ref}`)
    return item
  }
  function link(from: TaskRef, relation: Relation, to: TaskRef, event: SessionEvent): void {
    edges.push({ from, relation, to, evidence: evidence(event) })
  }
  function mark(ref: TaskRef, event: SessionEvent): void {
    const item = recorded(ref)
    if (item.evidence.at(-1)?.seq !== event.seq) item.evidence.push(evidence(event))
    observeMilestone(item.lifecycle, event)
  }
  function gap(ref: TaskRef, relation: Gap['relation'], reason: Gap['reason'], event: SessionEvent): void {
    gaps.push({ ref, relation, reason, evidence: evidence(event) })
  }

  // Resolve against the complete cut so a repeated call ID cannot silently select the last writer.
  const calls = Map.groupBy(own.filter(e => e.type === 'tool/call'), e => e.data.callId)
  const dispatches = Map.groupBy(own.filter(e => e.type === 'tool/ptc-dispatch-start'), e => e.data.subCallId)
  const registered = own.filter(e => e.type === 'job/registered')
  const jobs = Map.groupBy(registered.filter(e => e.data.owner === session), e => e.data.jobId)
  const runs = Map.groupBy(own.filter(e => e.type === 'tool-workflow/run-start'), e => e.data.runId)
  const members = Map.groupBy(own.filter(e => e.type === 'tool-workflow/agent-start'),
    e => JSON.stringify([e.data.runId, e.data.seq]))
  const settled = own.filter(e => e.type === 'job/settled')
  const ends = Map.groupBy(settled.filter(e => e.data.owner === session), e => e.data.jobId)
  const bySeq = new Map<number, TaskRef>()
  // Surface replacements such as pruned tool output describe an earlier execution.
  const results = Map.groupBy(own.filter(e => e.type === 'tool/result').filter(e => e.surfaceOp === 'append'),
    e => e.data.message.toolCallId)
  const dispatched = Map.groupBy(own.filter(e => e.type === 'tool/ptc-dispatch'), e => e.data.subCallId)
  const runEnds = Map.groupBy(own.filter(e => e.type === 'tool-workflow/run-end'), e => e.data.runId)
  const memberEnds = Map.groupBy(own.filter(e => e.type === 'tool-workflow/agent-end'),
    e => JSON.stringify([e.data.runId, e.data.seq]))
  function finish(ref: TaskRef, matches: readonly SessionEvent[], start: SessionEvent): void {
    const [end] = matches
    if (!end) gap(ref, 'settlement', 'missing', start)
    else if (matches.length > 1) gap(ref, 'settlement', 'ambiguous', end)
    else if (end.seq <= start.seq) gap(ref, 'settlement', 'out-of-order', end)
    else mark(ref, end)
  }
  function earlier(ref: TaskRef, relation: Gap['relation'], matches: readonly SessionEvent[], event: SessionEvent): TaskRef | undefined {
    const [match] = matches
    if (!match || matches.length !== 1) {
      gap(ref, relation, match ? 'ambiguous' : 'missing', event)
      return undefined
    }
    const target = bySeq.get(match.seq)
    if (!target || match.seq >= event.seq) gap(ref, relation, 'out-of-order', event)
    else return target
    return undefined
  }

  let step: TaskRef | undefined
  const revisions = new Map<string, TaskRef>()
  const tasks = new Map<string, TaskRef>()
  const children = new Map<string, TaskRef>()
  for (const event of own) {
    switch (event.type) {
      case 'step/start':
        step = node('step', String(event.data.step), event, 'step', event.data.turn)
        mark(step, event)
        break
      case 'step/end': {
        const ended = node('step', String(event.data.step), event, 'step', event.data.turn)
        if (ended === step) mark(ended, event)
        else gap(ended, 'origin', 'missing', event)
        step = undefined
        break
      }
      case 'turn/end':
        step = undefined
        break
      case 'tool/call': {
        const { turn, step: number, callId, name } = event.data
        const ref = node('call', callId, event, name, turn, number, event.seq)
        mark(ref, event)
        const sameStep = (data: { turn: number; step: number }) => data.turn === turn && data.step === number
        if (calls.get(callId)?.filter(e => sameStep(e.data)).length !== 1) gap(ref, 'settlement', 'ambiguous', event)
        else finish(ref, results.get(callId)?.filter(e => sameStep(e.data)) ?? [], event)
        bySeq.set(event.seq, ref)
        link(node('step', String(number), event, 'step', turn), 'invoked', ref, event)
        break
      }
      case 'tool/ptc-dispatch-start': {
        const { subCallId, rootCallId, name } = event.data
        const ref = node('dispatch', subCallId, event, name, rootCallId, event.seq)
        mark(ref, event)
        const sameDispatch = (data: typeof event.data) => data.rootCallId === rootCallId
          && data.parentCallId === event.data.parentCallId && data.name === name
        if (dispatches.get(subCallId)?.filter(e => sameDispatch(e.data)).length !== 1) gap(ref, 'settlement', 'ambiguous', event)
        else finish(ref, dispatched.get(subCallId)?.filter(e => sameDispatch(e.data)) ?? [], event)
        bySeq.set(event.seq, ref)
        const root = earlier(ref, 'dispatched', calls.get(rootCallId) ?? [], event)
        if (root) link(root, 'dispatched', ref, event)
        break
      }
      case 'job/registered': {
        const { jobId, kind, owner, toolCall } = event.data
        const ref = node('job', jobId, event, kind, owner)
        if (owner !== session) {
          gap(ref, 'origin', 'foreign-owner', event)
          break
        }
        if (jobs.get(jobId)?.length !== 1) {
          gap(ref, 'origin', 'ambiguous', event)
          break
        }
        bySeq.set(event.seq, ref)
        mark(ref, event)
        if (!ends.has(jobId)) gap(ref, 'settlement', 'missing', event)
        if (!toolCall) {
          gap(ref, 'origin', 'unrecorded', event)
          break
        }
        const { callId, rootCallId } = toolCall
        const root = earlier(ref, 'root-of', calls.get(rootCallId) ?? [], event)
        if (root) link(root, 'root-of', ref, event)
        if (callId === rootCallId) {
          if (root) link(root, 'started', ref, event)
        } else {
          const candidates = dispatches.get(callId)?.filter(e => e.data.rootCallId === rootCallId) ?? []
          const nested = earlier(ref, 'started', candidates, event)
          if (nested) link(nested, 'started', ref, event)
        }
        break
      }
      case 'job/settled': {
        const { jobId, owner, kind, status } = event.data
        const ref = node('job', jobId, event, kind, owner)
        const registrations = jobs.get(jobId) ?? []
        const [start] = registrations
        if (owner !== session) gap(ref, 'settlement', 'foreign-owner', event)
        else if (!start) gap(ref, 'settlement', 'missing', event)
        else if (registrations.length !== 1 || ends.get(jobId)?.length !== 1) {
          gap(ref, 'settlement', 'ambiguous', event)
        } else if (start.seq >= event.seq) gap(ref, 'settlement', 'out-of-order', event)
        else {
          recorded(ref).state = status
          mark(ref, event)
        }
        break
      }
      case 'tool-workflow/run-start': {
        const ref = node('workflow', event.data.runId, event, event.data.name)
        if (runs.get(event.data.runId)?.length === 1) mark(ref, event)
        else gap(ref, 'origin', 'ambiguous', event)
        if (!runEnds.has(event.data.runId)) gap(ref, 'settlement', 'missing', event)
        bySeq.set(event.seq, ref)
        gap(ref, 'origin', 'unrecorded', event)
        break
      }
      case 'tool-workflow/run-end': {
        const ref = node('workflow', event.data.runId, event, 'workflow')
        if (runEnds.get(event.data.runId)?.length !== 1) gap(ref, 'settlement', 'ambiguous', event)
        else if (earlier(ref, 'origin', runs.get(event.data.runId) ?? [], event)) {
          recorded(ref).state = event.data.stopReason
          mark(ref, event)
        }
        break
      }
      case 'tool-workflow/agent-start': {
        const { runId, seq, childId, label } = event.data
        const member = node('member', String(seq), event, label, runId)
        bySeq.set(event.seq, member)
        if (members.get(JSON.stringify([runId, seq]))?.length !== 1) {
          gap(member, 'child', 'ambiguous', event)
          break
        }
        mark(member, event)
        if (!memberEnds.has(JSON.stringify([runId, seq]))) gap(member, 'settlement', 'missing', event)
        const run = earlier(member, 'participated', runs.get(runId) ?? [], event)
        if (run) link(run, 'participated', member, event)
        link(member, 'child', node('child', childId, event, 'child'), event)
        break
      }
      case 'tool-workflow/agent-end': {
        const { runId, seq, outcome } = event.data
        const member = node('member', String(seq), event, 'member', runId)
        const starts = members.get(JSON.stringify([runId, seq])) ?? []
        if (memberEnds.get(JSON.stringify([runId, seq]))?.length !== 1) gap(member, 'settlement', 'ambiguous', event)
        else if (earlier(member, 'settlement', starts, event)) {
          recorded(member).state = outcome
          mark(member, event)
        }
        break
      }
      case 'subagent/catalog': {
        const parent = node('session', session, event, 'session')
        const child = node('child', event.data.childId, event, event.data.label ?? event.data.mode)
        children.set(event.data.childId, child)
        mark(child, event)
        link(parent, 'cataloged', child, event)
        break
      }
      case 'goal/change': {
        const change = event.data
        const { id, revision } = change.operation === 'clear' ? change.cleared : change.goal
        const goal = node('goal', id, event, change.operation === 'clear' ? 'goal' : change.goal.objective)
        const ref = node('goal-revision', String(revision), event, change.operation, id)
        recorded(ref).state = change.operation === 'clear' ? 'cleared' : change.goal.phase
        mark(goal, event)
        mark(ref, event)
        revisions.set(JSON.stringify([id, revision]), ref)
        link(goal, 'revised', ref, event)
        break
      }
      case 'user/message': {
        if (event.surfaceOp !== 'append') break
        const { source } = event.data
        if (source.kind === 'subagent-settled') {
          mark(node('child', source.senderSessionId, event, 'child'), event)
          break
        }
        if (source.kind !== 'goal' || source.round <= 0) break
        const round = node('round', String(source.round), event, 'goal round', source.goalId, source.revision)
        mark(round, event)
        const version = revisions.get(JSON.stringify([source.goalId, source.revision]))
        if (version) link(version, 'admitted', round, event)
        else gap(round, 'admitted', 'missing', event)
        if (step) link(round, 'entered', step, event)
        else gap(round, 'entered', 'missing', event)
        break
      }
      case 'team/task': {
        const { teamId, task } = event.data
        const root = node('team-task', task.id, event, task.subject, teamId)
        tasks.set(JSON.stringify([teamId, task.id]), root)
        const ref = node('task-revision', String(task.revision), event, task.subject, teamId, task.id)
        recorded(ref).state = task.status
        mark(root, event)
        mark(ref, event)
        link(root, 'revised', ref, event)
        for (const id of task.blockedBy) {
          const blocker = tasks.get(JSON.stringify([teamId, id]))
          if (blocker) link(ref, 'blocked-by', blocker, event)
          else gap(ref, 'blocked-by', 'missing', event)
        }
        if (task.ownerId) {
          const owner = children.get(task.ownerId) ?? node('session', task.ownerId, event, 'assignee')
          link(ref, 'assigned-to', owner, event)
        }
        break
      }
      case 'deliverables/presented': {
        const { callId, turn, files } = event.data
        const ref = node('delivery', String(event.seq), event, `${files.length} files`)
        mark(ref, event)
        const candidates = [...(calls.get(callId) ?? []).filter(e => e.data.turn === turn), ...dispatches.get(callId) ?? []]
        const origin = earlier(ref, 'presented', candidates, event)
        if (origin) link(origin, 'presented', ref, event)
        for (const [index, file] of files.entries()) {
          const artifact = node('artifact', file.path, event, file.description ?? file.path, event.seq, index)
          mark(artifact, event)
          link(ref, 'included', artifact, event)
        }
        break
      }
      default:
        // Other plugins own their event semantics.
        break
    }
  }
  const graph = { session, inheritedEventCount, nodes: [...nodes.values()], edges, gaps }
  return { ...graph, responsibilities: observeResponsibilities(graph, own) }
}
