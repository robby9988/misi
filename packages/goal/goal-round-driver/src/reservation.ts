/** Identity and admission checks for one automatic goal message. */

import { isDeepStrictEqual } from 'node:util'
import type { GoalMessageSource, GoalView } from '@deepseek-ai/dsh-goal'
import type { ContentBlock, MessageId, MessageSource } from '@deepseek-ai/dsh-llm'
import type { TurnEndReason } from '@deepseek-ai/dsh-session/types'
import { matchesActiveGoal } from './policy.ts'

type RoundIdentity = Omit<GoalMessageSource, 'kind'>

/** One queued, claimed, or admitted goal message retained until whole-agent quiescence. */
export interface RoundAttempt extends RoundIdentity {
  readonly messageId: MessageId
  readonly content: ContentBlock[]
  phase: 'queued' | 'claimed' | 'admitted'
  cancelled: boolean
  stale: boolean
}

/**
 * Release an unclaimed prompt even when the goal has since changed.
 * @param attempt - Reservation at whole-agent idle.
 * @param goal - Current view, possibly resumed since the cancellation.
 * @returns The queued message to withdraw and the exact goal to pause, if any.
 */
export function settleAtIdle(attempt: Readonly<RoundAttempt> | undefined, goal: GoalView | undefined): {
  withdraw: MessageId | undefined
  pause: GoalView | undefined
} {
  const dropped = attempt && (attempt.phase !== 'admitted' || attempt.cancelled)
  return {
    withdraw: attempt?.phase === 'queued' ? attempt.messageId : undefined,
    pause: dropped && matchesActiveGoal(goal, attempt) ? goal : undefined,
  }
}

/**
 * Preserve the durable goal phase on disposal or output exhaustion.
 * @param reason - Recorded terminal reason for the turn.
 * @param attempt - Outstanding round for this Agent.
 * @returns The cancellation to settle at idle, or a process-local disarm decision.
 */
export function turnDisposition(reason: TurnEndReason, attempt: RoundAttempt | undefined): 'ignore' | 'disarm' | RoundAttempt {
  if (reason.kind === 'max-tokens') return 'disarm'
  if (reason.kind !== 'aborted') return 'ignore'
  if (reason.reason.kind === 'disposed' || !attempt || attempt.phase === 'queued') return 'disarm'
  return attempt
}

/**
 * Exclude unnumbered goal context from automatic round admission.
 * @param source - Message supplied to the step.
 * @returns Whether the message requests a numbered round.
 */
export function isGoalRoundSource(source: MessageSource): source is GoalMessageSource {
  return source.kind === 'goal' && source.round > 0
}

/**
 * Compare logical round identities independently of inbox content.
 * @param source - Incoming goal message.
 * @param round - Reserved goal, revision and round.
 * @returns Whether both identify the same continuation.
 */
export function sameRound(source: GoalMessageSource, round: RoundIdentity): boolean {
  return source.goalId === round.goalId
    && source.revision === round.revision
    && source.round === round.round
}

/**
 * Match an inbox event to the exact reserved prompt.
 * @param content - Submitted prompt blocks.
 * @param source - Inbox message source.
 * @param attempt - Outstanding reservation.
 * @returns Whether the source and prompt match the reservation.
 */
export function sameQueued(content: readonly ContentBlock[], source: MessageSource, attempt: RoundAttempt): boolean {
  return isGoalRoundSource(source) && sameRound(source, attempt) && isDeepStrictEqual(content, attempt.content)
}

/**
 * Check a claim against live state before and after downstream step hooks.
 * @param attempt - Reservation owned by the current Agent.
 * @param goal - Live goal at this admission check.
 * @param content - Submitted prompt blocks.
 * @param source - Numbered continuation being admitted.
 * @returns Whether this claim still represents the next authorized round.
 */
export function canAdmit(
  attempt: Readonly<RoundAttempt> | undefined,
  goal: GoalView | undefined,
  content: readonly ContentBlock[],
  source: GoalMessageSource,
): boolean {
  return attempt?.phase === 'claimed' && !attempt.stale
    && sameQueued(content, source, attempt)
    && matchesActiveGoal(goal, source)
    && source.round === goal.roundsStarted + 1
}
