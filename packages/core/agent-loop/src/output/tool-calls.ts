/** Preflight, execution, and recovery of structured calls from one model step. @module */
import type { Context } from '@deepseek-ai/cordis'
import type { Agent } from '@deepseek-ai/dsh-agent'
import type { ToolCallBlock } from '@deepseek-ai/dsh-llm'
import { ToolCallRecovery } from '@deepseek-ai/dsh-session'
import { ToolBatchExecutionError, type ToolBatchResult } from '@deepseek-ai/dsh-tools'
import { deepFreeze } from '@deepseek-ai/dsh-util-values'
import type { ModelAttempt, StepEndReason } from '../step.ts'
import type { AttemptPrefetcher } from './prefetch.ts'

/**
 * Observe the step until its final result, including any calls left pending on failure.
 * @param agent - owner of the open step.
 * @returns recovery and disposal operations for this step.
 */
export function trackToolCalls(agent: Agent) {
  const recovery = new ToolCallRecovery()
  const dispose = agent.ctx.on('session/event', (session, event) => {
    if (session === agent.session) recovery.observe(event)
  })
  return {
    dispose,
    recover(error: unknown): void {
      try {
        for (const event of recovery.results()) {
          agent.session.append('tool/result', event.data, {
            surfaceOp: 'append',
            ...event.sourceEventSeqs === undefined ? {} : { sourceEventSeqs: event.sourceEventSeqs },
          })
        }
      } catch (recoveryError: unknown) {
        throw new AggregateError([error, recoveryError], 'Step failed and its pending tool results could not be recorded', { cause: error })
      }
    },
  }
}

/**
 * Offer an authorized, complete read call to the attempt's warm-up pool.
 * @param ctx - context that owns the loop services.
 * @param attempt - input and declarations used by the current stream.
 * @param prefetcher - pool cancelled with this attempt.
 * @param block - completed tool call from the provider.
 */
export function prefetchToolCall(ctx: Context, attempt: ModelAttempt, prefetcher: AttemptPrefetcher, block: ToolCallBlock): void {
  const { toolStep } = attempt
  const definition = ctx.tools.get(block.name, toolStep.agent)
  if (definition?.accessMode !== 'read' || !toolStep.declares(definition)) return
  const warm = definition.prefetch?.bind(definition)
  if (warm === undefined) return
  const args: unknown = JSON.parse(block.arguments)
  if (args !== null && typeof args === 'object' && !Array.isArray(args)) {
    prefetcher.offer(block.id, signal => warm(deepFreeze(args), signal))
  }
}

/** Completed calls may contribute context even if another call in the batch failed. */
function queueContexts(agent: Agent, batch: ToolBatchResult): void {
  for (const context of batch.additionalContexts) agent.inbox.append('next-step', context)
}

/**
 * Run the declared calls and return their additional context in model order.
 * @param ctx - context that owns the loop services.
 * @param attempt - request whose tool identities govern execution.
 * @param calls - structured calls from the committed reply.
 * @returns a completed step for a concluding batch, otherwise null for a continuation.
 */
export async function executeToolCalls(
  ctx: Context,
  attempt: ModelAttempt,
  calls: readonly ToolCallBlock[],
): Promise<StepEndReason | null> {
  const { position, request, toolStep } = attempt
  const { agent } = toolStep
  const maxParallelToolCalls = ctx.agentLoop.config.maxParallelToolCalls.get()
  try {
    const result = await ctx.tools.execute({
      calls, signal: request.signal, agent, log: position, maxParallelToolCalls, toolStep,
    })
    queueContexts(agent, result)
    return result.concluded ? { kind: 'completed' } : null
  } catch (error: unknown) {
    if (!(error instanceof ToolBatchExecutionError)) throw error
    queueContexts(agent, error.partial)
    throw error.cause
  }
}
