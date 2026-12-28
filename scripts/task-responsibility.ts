/** Historical role bindings and the domain checks attached to those bindings. */
import type { SessionEvent } from '@deepseek-ai/dsh-session'
import type { TaskObservation, TaskRef } from './task-observation.ts'

type Actor = `session:${string}` | TaskRef | 'jobs:service:jobs' | 'goal:service:goals' | 'tool-workflow:package:root'
type Evidence = { seq: number; event: string }
type Binding =
  | { basis: 'recorded'; role: 'initiator' | 'owner' | 'assignee' | 'executor' | 'parent' | 'recipient' | 'scope' }
  | { basis: 'policy'; role: 'cleanup'; rule: 'cancel-on-dispose' | 'dispose-run' }
  | {
    basis: 'policy'
    role: 'control'
    rule: 'job-owner' | 'team-lead' | 'team-assignee' | 'goal-revision' | 'live-ancestor'
    operations: string[]
  }

/** A role at one event. Policy rows identify required checks, never a live permission grant. */
export type Responsibility = Binding & {
  subject: TaskRef
  actor: Actor
  evidence: Evidence
}

function sessionActor(id: string): Actor {
  return `session:${id}`
}

/**
 * Relate the owning registry, callers and recipients to already matched objects.
 * @param graph - Complete graph before any directional query.
 * @param events - Local events after excluding inherited history.
 * @returns Recorded assignments and control rules scoped to their original evidence.
 */
export function observeResponsibilities(
  graph: Pick<TaskObservation, 'session' | 'nodes' | 'edges'>, events: readonly SessionEvent[],
): Responsibility[] {
  const rows: Responsibility[] = []
  const bySeq = new Map<number, SessionEvent>(events.map(event => [event.seq, event]))
  const local = sessionActor(graph.session)
  for (const edge of graph.edges) {
    if (edge.relation === 'started' || edge.relation === 'presented') {
      rows.push({ subject: edge.to, actor: edge.from, basis: 'recorded', role: 'initiator', evidence: edge.evidence })
    }
  }
  for (const node of graph.nodes) {
    for (const milestone of node.lifecycle.history) {
      const event = bySeq.get(milestone.seq)
      if (!event) throw new Error(`Missing responsibility evidence at ${milestone.seq}`)
      const evidence = { seq: event.seq, event: event.type }
      const bind = (actor: Actor, binding: Binding): void => {
        rows.push({ subject: node.ref, actor, evidence, ...binding })
      }
      switch (event.type) {
        case 'job/registered': {
          const owner = sessionActor(event.data.owner)
          bind(owner, { basis: 'recorded', role: 'owner' })
          bind(owner, { basis: 'policy', role: 'control', rule: 'job-owner', operations: ['read', 'wait', 'kill', 'remove'] })
          bind('jobs:service:jobs', { basis: 'policy', role: 'cleanup', rule: 'cancel-on-dispose' })
          break
        }
        case 'team/task': {
          if (node.kind !== 'task-revision' || String(event.data.teamId) !== graph.session) break
          const { ownerId, status } = event.data.task
          if (ownerId) bind(sessionActor(ownerId), { basis: 'recorded', role: 'assignee' })
          if (status === 'deleted') break
          const shared = ['edit', 'set_dependencies', 'delete']
          if (status === 'in_progress') shared.push('release', 'complete')
          if (status === 'completed') shared.push('reopen')
          const operations = status === 'completed' ? shared : [...shared, 'reassign']
          bind(local, { basis: 'policy', role: 'control', rule: 'team-lead', operations })
          if (ownerId && ownerId !== graph.session) {
            bind(sessionActor(ownerId), { basis: 'policy', role: 'control', rule: 'team-assignee', operations: shared })
          }
          break
        }
        case 'goal/change':
          if (node.kind !== 'goal-revision') break
          bind(local, { basis: 'recorded', role: 'scope' })
          if (event.data.operation !== 'clear') {
            bind('goal:service:goals', { basis: 'policy', role: 'control', rule: 'goal-revision', operations: ['compare-and-set'] })
          }
          break
        case 'tool-workflow/run-start':
          bind(local, { basis: 'recorded', role: 'parent' })
          bind('tool-workflow:package:root', { basis: 'policy', role: 'cleanup', rule: 'dispose-run' })
          break
        case 'tool-workflow/agent-start':
          bind(sessionActor(event.data.childId), { basis: 'recorded', role: 'executor' })
          break
        case 'subagent/catalog':
          bind(local, { basis: 'recorded', role: 'parent' })
          bind(local, { basis: 'policy', role: 'control', rule: 'live-ancestor', operations: ['interrupt'] })
          break
        case 'user/message':
          if (event.data.source.kind === 'subagent-settled') bind(local, { basis: 'recorded', role: 'recipient' })
          break
        default:
          // Completion and settlement records alone identify no controller.
          break
      }
    }
  }
  return rows.sort((a, b) => a.evidence.seq - b.evidence.seq)
}
