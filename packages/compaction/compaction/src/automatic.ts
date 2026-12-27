/** Shared automatic compaction listeners for backends with routed pressure and overflow policies. */

import type { Context } from '@deepseek-ai/cordis'
import type { LlmCallConfig } from '@deepseek-ai/dsh-llm'
import type { EpochHeader } from '@deepseek-ai/dsh-session'
import type { CompactionAgentContext, CompactionTrigger } from './index.ts'
import type { CompactionResult } from './types.ts'
import { createPressureCheck, type PressureCheck } from './input/pressure.ts'
import { createOverflowRecovery, type OverflowRecovery } from './output/overflow.ts'

/** Policy and compaction operations supplied by a single backend instance. */
export interface AutomaticCompactionOptions<A extends CompactionAgentContext> {
  readonly label: string
  readonly compactIfNeeded: (agent: A, trigger: CompactionTrigger, signal: AbortSignal) => Promise<CompactionResult | null>
  readonly compactForSwitch: (agent: A, header: EpochHeader, signal: AbortSignal) => Promise<CompactionResult | null>
  readonly maxOverflowRetries: (target: Pick<LlmCallConfig, 'provider' | 'model'>) => number
}

/** A single instance owns both the step check and its response recovery listeners. */
export type AutomaticCompactionListeners<A> = OverflowRecovery<A> & { preStep: PressureCheck<A> }

/**
 * Create one set of listeners with backend-local warning and retry state.
 * @param ctx - service context for diagnostics.
 * @param options - backend policy and compaction operations.
 * @returns listeners for pre-step pressure, overflow recovery and retry resets.
 */
export function createAutomaticCompaction<A extends CompactionAgentContext>(
  ctx: Context,
  options: AutomaticCompactionOptions<A>,
): AutomaticCompactionListeners<A> {
  const logResult = (result: CompactionResult, trigger: string): void => {
    ctx.logger.info(
      `${options.label} (${trigger}): shadowed ${result.shadowedSeqs.length} surface nodes `
      + `(seqs ${result.shadowedRange.start}-${result.shadowedRange.end}, ~${result.shadowedTokenCount} tokens)`,
    )
  }
  return {
    preStep: createPressureCheck(ctx, options, logResult),
    ...createOverflowRecovery(ctx, options, logResult),
  }
}
