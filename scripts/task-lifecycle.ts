/** Durable milestones on independent axes. A recorded start describes history, not liveness. */
import type { SessionEvent } from '@deepseek-ai/dsh-session'

type Phase = 'unknown' | 'cataloged' | 'admitted' | 'pending' | 'active' | 'paused' | 'blocked'
  | 'started' | 'ended' | 'settled' | 'removed' | 'presented'
type Outcome = 'unknown' | 'succeeded' | 'failed' | 'cancelled' | 'refused' | 'limited'

interface Facts {
  phase: Phase
  outcome: Outcome
  cleanup: 'unknown' | 'attempted'
  delivery: 'unknown' | 'presented' | 'notice-received'
  objective: 'unknown' | 'complete'
}

interface Milestone extends Facts {
  seq: number
  event: string
  raw: string
  producerReported?: boolean
  cause?: string
}

const initial: Facts = { phase: 'unknown', outcome: 'unknown', cleanup: 'unknown', delivery: 'unknown', objective: 'unknown' }

/** The latest recorded facts and the ordered observations that support them. */
export interface TaskLifecycle extends Facts {
  history: Milestone[]
}

/**
 * Start with no evidence about execution or delivery.
 * @returns An independent history for one object.
 */
export function emptyLifecycle(): TaskLifecycle {
  return { ...initial, history: [] }
}

function outcome(raw: string): Outcome {
  switch (raw) {
    case 'completed': return 'succeeded'
    case 'error':
    case 'failed': return 'failed'
    case 'aborted':
    case 'killed':
    case 'cancelled': return 'cancelled'
    case 'refusal': return 'refused'
    case 'max-tokens': return 'limited'
    default: return 'unknown' // Providers may extend child stop reasons.
  }
}

/**
 * Record a verified event on its owning object. Each revision or activation supplies fresh facts.
 * @param lifecycle - Observation owned by the selected node.
 * @param event - Matched durable record in Session order.
 */
export function observeMilestone(lifecycle: TaskLifecycle, event: SessionEvent): void {
  function record(raw: string, phase: Phase, facts: Partial<Omit<Facts, 'phase'>> = {}): void {
    const current = { ...initial, phase, ...facts }
    Object.assign(lifecycle, current)
    const job = event.type === 'job/settled'
      ? { cause: event.data.cause, producerReported: event.data.producerReported }
      : {}
    lifecycle.history.push({ ...current, seq: event.seq, event: event.type, raw, ...job })
  }
  switch (event.type) {
    case 'subagent/catalog':
      record(event.data.mode, 'cataloged')
      break
    case 'user/message': {
      const { source } = event.data
      if (source.kind === 'goal') record('admitted', 'admitted')
      if (source.kind === 'subagent-settled') {
        const reason = source.stopReason ?? 'unreported'
        record(reason, 'settled', { outcome: outcome(reason), delivery: 'notice-received' })
      }
      break
    }
    case 'goal/change': {
      const change = event.data
      if (change.operation === 'clear') record('cleared', 'removed')
      else if (change.goal.phase === 'complete') record('complete', 'settled', { objective: 'complete' })
      else record(change.goal.phase, change.goal.phase)
      break
    }
    case 'team/task': {
      const { status } = event.data.task
      const phase = { pending: 'pending', in_progress: 'active', completed: 'settled', deleted: 'removed' } as const
      record(status, phase[status])
      break
    }
    case 'step/start':
    case 'tool/call':
    case 'tool/ptc-dispatch-start':
    case 'job/registered':
    case 'tool-workflow/run-start':
    case 'tool-workflow/agent-start':
      record(event.type, 'started')
      break
    case 'step/end':
      record(event.type, 'ended')
      break
    case 'tool/result':
    case 'tool/ptc-dispatch': {
      const failed = event.type === 'tool/result' ? event.data.message.isError : event.data.isError
      record(failed ? 'error' : 'returned', 'settled', { outcome: failed ? 'failed' : 'succeeded' })
      break
    }
    case 'job/settled':
      record(event.data.status, 'settled', { outcome: outcome(event.data.status) })
      break
    case 'tool-workflow/run-end':
      record(event.data.stopReason, 'settled', { outcome: outcome(event.data.stopReason), cleanup: 'attempted' })
      break
    case 'tool-workflow/agent-end':
      record(event.data.outcome, 'settled', { outcome: outcome(event.data.outcome) })
      break
    case 'deliverables/presented':
      record('presented', 'presented', { delivery: 'presented' })
      break
    default:
      // Other plugin events supply no lifecycle facts here.
      break
  }
}
