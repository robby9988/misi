/** Continuation decisions over detached goal views. The driver owns all mutations. */

import type { GoalMessageSource, GoalView } from '@deepseek-ai/dsh-goal'

/**
 * Check both the durable phase and the current process's continuation grant.
 * @param goal - Current goal and its process-local activation.
 * @returns Whether automatic scheduling is authorized.
 */
export function drivable(goal: GoalView | undefined): goal is GoalView {
  return goal !== undefined && goal.phase === 'active' && goal.activation === 'armed'
}

/**
 * Prevent a cancelled round from pausing or blocking a resumed revision.
 * @param goal - Latest live view.
 * @param reservation - Identity captured before a possibly asynchronous action.
 * @returns Whether the reservation still owns the active revision.
 */
export function matchesActiveGoal(
  goal: GoalView | undefined,
  reservation: Pick<GoalMessageSource, 'goalId' | 'revision'>,
): goal is GoalView {
  return drivable(goal) && goal.id === reservation.goalId && goal.revision === reservation.revision
}

/**
 * Apply the round cap only while the goal permits automatic work.
 * @param goal - Live goal after checkpoint and descendant work.
 * @returns Whether to wait, block at the cap or reserve the next unspent round.
 */
export function nextRound(goal: GoalView | undefined):
  | { kind: 'wait' }
  | { kind: 'limit'; goal: GoalView }
  | { kind: 'reserve'; goal: GoalView; round: number } {
  if (!drivable(goal)) return { kind: 'wait' }
  if (goal.roundsStarted >= goal.maxGoalRounds) return { kind: 'limit', goal }
  return { kind: 'reserve', goal, round: goal.roundsStarted + 1 }
}
