/** Check history pressure before committing the claimed input or switching routes. */

import type { Context } from '@deepseek-ai/cordis'
import { LlmError, type LlmCallConfig } from '@deepseek-ai/dsh-llm'
import type { AutomaticCompactionOptions } from '../automatic.ts'
import type { CompactionAgentContext } from '../index.ts'
import type { CompactionResult } from '../types.ts'
import { switchedHeader } from '../route.ts'

/** Target-specific pressure configuration failure eligible for warning suppression. */
export class TargetPressureConfigError extends Error {
  /**
   * @param targetKey - exact provider/model route used as the warning key.
   * @param message - actionable configuration failure detail.
   */
  constructor(readonly targetKey: string, message: string) {
    super(message)
  }
}

/** Pre-step fields used to price the selected model before admission. */
interface PressureStep<A> {
  agent: A
  signal: AbortSignal
  modelSelection: Readonly<Pick<LlmCallConfig, 'provider' | 'model' | 'reasoningEffort'>>
}

/** A pressure check preserves the downstream step decision. */
export type PressureCheck<A> = <T>(step: PressureStep<A>, next: () => Promise<T>) => Promise<T>

/**
 * Check the next route before step admission. A failed switch leaves the claimed batch recoverable.
 * @param ctx - service context for pressure warnings.
 * @param options - backend operations and diagnostic label.
 * @param logResult - report a committed reduction.
 * @returns a pre-step listener that delegates after each accepted pressure check.
 */
export function createPressureCheck<A extends CompactionAgentContext>(
  ctx: Context,
  options: AutomaticCompactionOptions<A>,
  logResult: (result: CompactionResult, trigger: string) => void,
): PressureCheck<A> {
  const warnedPressureConfigTargets = new Set<string>()
  return async ({ agent, signal, modelSelection }, next) => {
    if (signal.aborted) return next()
    const switched = switchedHeader(agent.session.requestHeader(), modelSelection)
    if (switched !== undefined) {
      try {
        const result = await options.compactForSwitch(agent, switched, signal)
        if (result !== null) logResult(result, 'model switch')
      } catch (error: unknown) {
        signal.throwIfAborted()
        const message = error instanceof Error ? error.message : String(error)
        throw new LlmError(
          `Cannot switch to ${modelSelection.provider}/${modelSelection.model}: context compaction failed: ${message}. `
          + 'The previous request model is preserved; retry or select a model with a larger context window.',
          'MODEL_SWITCH_COMPACTION_FAILED',
          { cause: error },
        )
      }
      return next()
    }
    try {
      const result = await options.compactIfNeeded(agent, 'pressure', signal)
      if (result !== null) logResult(result, 'step pressure')
    } catch (error: unknown) {
      if (error instanceof TargetPressureConfigError) {
        if (warnedPressureConfigTargets.has(error.targetKey)) return next()
        warnedPressureConfigTargets.add(error.targetKey)
      }
      const message = error instanceof Error ? error.message : String(error)
      ctx.logger.warn(`step ${options.label} failed: ${message}; continuing the turn`)
    }
    return next()
  }
}
