/** Live Session projection state with reconnect baselines. */

import type { Context } from '@deepseek-ai/cordis'
import { RemoteError } from '@deepseek-ai/dsh-typert-protocol'
import { Deque } from '@deepseek-ai/dsh-util-values'
import type {
  Session, SessionId,
} from '@deepseek-ai/dsh-session'
import type {
  SessionControlBaseline,
  SessionControlFrame,
  SessionProjectionBaseline,
  SessionProjectionUpdate,
  SessionProjectionValues,
} from './types.ts'

/** Default maximum queued live control frames retained for one subscriber before disconnecting it to resync. */
export const DEFAULT_CONTROL_QUEUE_MAX_ITEMS = 4096

/** Owns the Host-wide Session control stream. */
export class SessionControlController {
  private readonly streams = new Set<ControlQueue>()
  private readonly maxQueueItems: number

  /**
   * @param ctx - Host context carrying live Agent and projection services.
   * @param maxQueueItems - Maximum buffered live frames per control subscriber before failing that subscriber cleanly.
   */
  constructor(private readonly ctx: Context, maxQueueItems = DEFAULT_CONTROL_QUEUE_MAX_ITEMS) {
    if (!Number.isSafeInteger(maxQueueItems) || maxQueueItems < 1) {
      throw new RangeError(`session-controller: controlQueueMaxItems must be a positive safe integer, got ${String(maxQueueItems)}`)
    }
    this.maxQueueItems = maxQueueItems
    ctx.sessionProjections.onEventChanged((session, changes, seq) => {
      this.broadcast({
        type: 'projection',
        sessionId: session.id,
        seq,
        // Every projection definition validates its value before change publication.
        changes: changes as SessionProjectionUpdate['changes'],
      })
    })
    ctx.effect(() => () => {
      for (const stream of this.streams) stream.end()
      this.streams.clear()
    }, 'session-controller.control')
  }

  /**
   * Open one generation of Host-wide live control state.
   * @param signal - Remote stream cancellation.
   * @returns one complete baseline followed by live replacement frames.
   */
  async *control(signal: AbortSignal): AsyncIterable<SessionControlFrame> {
    signal.throwIfAborted()
    const queue = new ControlQueue(this.maxQueueItems)
    this.streams.add(queue)
    try {
      yield { type: 'baseline', value: this.baseline() }
      yield* queue.iterate(signal)
    } finally {
      this.streams.delete(queue)
      queue.end()
    }
  }

  private baseline(): SessionControlBaseline {
    const sessions = this.ctx.sessions.list()
    return {
      projections: this.projectionBaseline(sessions),
    }
  }

  private projectionBaseline(
    sessions: readonly Session[],
  ): Readonly<Record<SessionId, SessionProjectionBaseline>> {
    const blocks = Object.create(null) as Record<SessionId, SessionProjectionBaseline>
    for (const session of sessions) {
      const snapshot = this.ctx.sessionProjections.snapshot(session)
      blocks[session.id] = {
        asOfSeq: snapshot.asOfSeq,
        // Every projection definition validates its value before snapshot publication.
        values: snapshot.values as SessionProjectionValues,
      }
    }
    return blocks
  }

  private broadcast(frame: SessionControlFrame): void {
    for (const stream of this.streams) {
      if (!stream.push(frame)) this.streams.delete(stream)
    }
  }
}

class ControlQueue {
  private readonly buffer = new Deque<SessionControlFrame>()
  private wake: (() => void) | undefined
  private done = false
  private failure: RemoteError | undefined

  constructor(private readonly maxItems: number) {}

  push(frame: SessionControlFrame): boolean {
    if (this.done) return false
    if (this.buffer.size >= this.maxItems) {
      this.failure = new RemoteError(
        'gateway/internal',
        `Session control stream buffer exceeded maximum capacity (${String(this.maxItems)} items); reconnect to resynchronize`,
        {},
      )
      this.buffer.clear()
      this.end()
      return false
    }
    this.buffer.pushBack(frame)
    const wake = this.wake
    this.wake = undefined
    wake?.()
    return true
  }

  end(): void {
    if (this.done) return
    this.done = true
    const wake = this.wake
    this.wake = undefined
    wake?.()
  }

  async *iterate(signal: AbortSignal): AsyncIterable<SessionControlFrame> {
    const onAbort = (): void => { this.end() }
    signal.addEventListener('abort', onAbort, { once: true })
    try {
      while (!this.done && !signal.aborted) {
        const frame = this.buffer.popFront()
        if (frame !== undefined) {
          yield frame
          continue
        }
        await new Promise<void>((resolve) => { this.wake = resolve })
      }
      if (this.failure !== undefined) {
        if (signal.aborted) return
        throw this.failure
      }
      while (this.buffer.size > 0 && !signal.aborted) yield this.buffer.popFront() as SessionControlFrame
    } finally {
      signal.removeEventListener('abort', onAbort)
      this.end()
    }
  }
}
