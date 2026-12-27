/** Recover request overflows only after durable history replacement, within the routed retry budget. */

import type { Context } from '@deepseek-ai/cordis'
import { CONTEXT_WINDOW_EXCEEDED_CODE, type LlmFailure } from '@deepseek-ai/dsh-llm'
import type { Session, SessionEvent } from '@deepseek-ai/dsh-session'
import type { AutomaticCompactionOptions } from '../automatic.ts'
import type { CompactionAgentContext } from '../index.ts'
import type { CompactionResult } from '../types.ts'
import { routedTarget } from '../route.ts'

/** Recovery and reset listeners sharing the retry counters of one backend. */
export interface OverflowRecovery<A> {
  onStatus: (change: { agent: A; status: string }) => void
  onSessionEvent: (session: Session, event: SessionEvent) => void
  requestError: <T>(
    request: { agent: A; failure: LlmFailure; signal: AbortSignal },
    next: () => Promise<T>,
  ) => Promise<T | { kind: 'retry' }>
}

/**
 * Track consecutive overflows per agent until an assistant message or idle transition.
 * @param ctx - service context for recovery diagnostics.
 * @param options - backend operations and route-specific retry policy.
 * @param logResult - report a committed reduction.
 * @returns listeners for response failures, durable completions and idle transitions.
 */
export function createOverflowRecovery<A extends CompactionAgentContext>(
  ctx: Context,
  options: AutomaticCompactionOptions<A>,
  logResult: (result: CompactionResult, trigger: string) => void,
): OverflowRecovery<A> {
  const overflowRetries = new WeakMap<A, number>()
  const overflowAgents = new WeakMap<Session, A>()

  const onStatus: OverflowRecovery<A>['onStatus'] = ({ agent, status }) => {
    if (status === 'idle') overflowRetries.delete(agent)
  }

  const onSessionEvent: OverflowRecovery<A>['onSessionEvent'] = (session, event) => {
    if (event.type !== 'assistant/message') return
    const agent = overflowAgents.get(session)
    if (agent !== undefined) overflowRetries.delete(agent)
  }

  const requestError: OverflowRecovery<A>['requestError'] = async ({ agent, failure, signal }, next) => {
    if (failure.code !== CONTEXT_WINDOW_EXCEEDED_CODE || signal.aborted) return next()
    overflowAgents.set(agent.session, agent)
    const target = routedTarget(agent.session)
    if (target === undefined) return next()
    const maxRetries = options.maxOverflowRetries(target)
    const retries = overflowRetries.get(agent) ?? 0
    if (retries >= maxRetries) return next()

    const generation = agent.session.surface.replaceGeneration
    let result: CompactionResult | null
    try {
      result = await options.compactIfNeeded(agent, 'context-overflow', signal)
    } catch (recoveryError: unknown) {
      const message = recoveryError instanceof Error ? recoveryError.message : String(recoveryError)
      // Pruning can replace history even when the following summary fails.
      // oxlint-disable-next-line typescript/no-unnecessary-condition -- the signal can abort while recovery is awaited.
      if (!signal.aborted && agent.session.surface.replaceGeneration > generation) {
        ctx.logger.warn(
          `context-overflow compaction failed after durable surface progress: ${message}; `
          + 'retrying from the replacement surface',
        )
        overflowRetries.set(agent, retries + 1)
        return { kind: 'retry' }
      }
      ctx.logger.warn(
        // oxlint-disable-next-line typescript/no-unnecessary-condition -- the signal can abort while recovery is awaited.
        `context-overflow compaction failed: ${message}; ${signal.aborted
          ? 'cancellation prevents retry'
          : 'preserving the original request error'}`,
      )
      return next()
    }
    // oxlint-disable-next-line typescript/no-unnecessary-condition -- the signal can abort while compaction is awaited.
    if (signal.aborted
      || agent.session.surface.replaceGeneration <= generation) return next()
    if (result !== null) logResult(result, 'context overflow recovery')
    overflowRetries.set(agent, retries + 1)
    return { kind: 'retry' }
  }

  return { onStatus, onSessionEvent, requestError }
}
