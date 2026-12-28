/** Per-installation coordination of job reads, cancellation acknowledgements and completion notices. */

import type { Context } from '@deepseek-ai/cordis'
import type { Agent } from '@deepseek-ai/dsh-agent'
import type { JobId, JobEvent, JobView, JobRead } from '@deepseek-ai/dsh-jobs'
import type { MessageId } from '@deepseek-ai/dsh-llm'
import type { CompletionDelivery } from './index.ts'
import { completionNotice } from './notice.ts'
import { publicJob, renderModelDelta, type PublicJobSnapshot } from './render.ts'

/** A consuming read stays available until the notice or an explicit read delivers it. */
interface PendingNotice {
  readonly owner: NonNullable<JobView['owner']>
  readonly messageId: MessageId
  /** Whether the notice carries `held`; otherwise `job_output` returns it. */
  readonly inline: boolean
  /** The consuming read taken at settlement, absent when the read stayed in the registry. */
  readonly held?: string
}

/** Combine the output delta and one-time result while keeping status separate. */
function readBody(read: JobRead): { text: string; job: PublicJobSnapshot } {
  const delta = renderModelDelta(read.chunks, read.lossy, read.job.output.spillPaths ?? [])
  const text = read.result === undefined
    ? delta
    : `${delta}${delta.length > 0 && !delta.endsWith('\n') ? '\n' : ''}${read.result}`
  return { text, job: publicJob(read.job) }
}

type SettledEvent = Extract<JobEvent, { type: 'settled' }>

/** Parallel waits released by user input can share one unsettled delivery. */
interface ReleasedReads {
  pending: number
  withheld?: SettledEvent
}

/** Operations used by the job event subscription and the model-facing tools. */
interface JobDelivery {
  readonly onEvent: (event: JobEvent) => void
  acknowledgeKill(id: JobId): void
  beginReleasedRead(id: JobId): () => void
  collect(read: JobRead): { text: string; job: PublicJobSnapshot }
}

/**
 * Track completion delivery for one scoped controller.
 * @param ctx - Plugin context owning inbox and session listeners.
 * @param delivery - Idle owner notification policy.
 * @param wakeBudget - Consecutive wake limit per Agent.
 * @param inlineBytes - Maximum size of an inline completion.
 * @returns Handlers sharing this controller's pending reads and notices.
 */
export function createJobDelivery(
  ctx: Context,
  delivery: CompletionDelivery,
  wakeBudget: number | undefined,
  inlineBytes: number,
): JobDelivery {
  // Turns this plugin opened on each owner since that owner last consumed
  // human input. Keyed by the exact Agent, so a same-session replacement
  // starts with a full budget.
  const spentWakes = new WeakMap<Agent, number>()
  const pending = new Map<JobId, PendingNotice>()

  if (delivery === 'wakeup' && wakeBudget !== undefined) {
    ctx.on('agent/inbox/claimed', ({ agent, message }) => {
      // Claiming is the point the human's input actually enters a step; a notice
      // this plugin itself queued must not refill the budget it just spent.
      if (message.source.kind === 'user') spentWakes.delete(agent)
    })
  }
  ctx.on('session/event', (session, event) => {
    if (event.type !== 'user/message' || event.data.source.kind !== 'tool-jobs') return
    for (const [id, notice] of pending) {
      if (notice.messageId !== event.data.id || notice.owner !== session.id) continue
      // A logged notice keeps only a read it did not carry, for `job_output`.
      if (notice.inline || notice.held === undefined) pending.delete(id)
    }
  })

  const killedByModel = new Set<JobId>()
  const releasedReads = new Map<JobId, ReleasedReads>()

  function beginReleasedRead(id: JobId): () => void {
    const claim: ReleasedReads = releasedReads.get(id) ?? { pending: 0 }
    releasedReads.set(id, claim)
    claim.pending += 1
    return () => {
      claim.pending -= 1
      if (claim.pending !== 0 || releasedReads.get(id) !== claim) return
      releasedReads.delete(id)
      if (claim.withheld) deliverSettlement(claim.withheld)
    }
  }

  function deliverSettlement(event: SettledEvent): void {
    if (event.cause === 'teardown' || event.job.owner === undefined) return
    // The destination is the agent registered for the owner session now. An
    // owned job needed the agent registry to start, so the registry is only
    // absent here when it left before settlement — and then no inbox is left.
    const owner = ctx.get('agents')?.get(event.job.owner)
    if (owner === undefined) return
    // A stream longer than the bound cannot fit, so the read stays in the
    // registry. A read whose result makes the notice too long is held for
    // `job_output`, whose result the tool pipeline bounds and spills.
    const held = inlineBytes > 0 && event.job.output.total <= inlineBytes
      ? readBody(ctx.jobs.read(event.job.id, event.job.owner)).text
      : undefined
    const { message, inline } = completionNotice(event.job, held, inlineBytes)
    pending.set(event.job.id, {
      owner: event.job.owner, messageId: message.id, inline, ...held === undefined ? {} : { held },
    })
    if (delivery === 'wakeup' && owner.status === 'idle') {
      if (wakeBudget === undefined) {
        owner.followup(message)
        return
      }
      const spent = spentWakes.get(owner) ?? 0
      if (spent < wakeBudget) {
        spentWakes.set(owner, spent + 1)
        owner.followup(message)
        return
      }
    }
    owner.inject(message)
  }

  function onEvent(event: JobEvent): void {
    if (event.type === 'removed') {
      killedByModel.delete(event.job.id)
      pending.delete(event.job.id)
      releasedReads.delete(event.job.id)
      return
    }
    if (event.type !== 'settled') return
    if (killedByModel.delete(event.job.id) || event.awaited) return
    const claim = releasedReads.get(event.job.id)
    if (claim) {
      claim.withheld = event
      return
    }
    deliverSettlement(event)
  }

  function collect(read: JobRead): { text: string; job: PublicJobSnapshot } {
    const body = readBody(read)
    const id = read.job.id
    const claim = releasedReads.get(id)
    if (claim) delete claim.withheld
    const notice = pending.get(id)
    if (notice !== undefined) {
      pending.delete(id)
      // This result covers everything the pending notice reports.
      ctx.get('agents')?.get(notice.owner)?.inbox.remove(notice.messageId)
      body.text = `${notice.held ?? ''}${body.text}`
    }
    return body
  }

  return {
    onEvent,
    beginReleasedRead,
    collect,
    acknowledgeKill(id) { killedByModel.add(id) },
  }
}
