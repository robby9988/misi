/** Data shared by the driver and the two sides of a model step. @module */
import type { GenerateOptions, PreparedLlmCall } from '@deepseek-ai/dsh-llm'
import type { SessionEventMap, TurnEndReason } from '@deepseek-ai/dsh-session'
import type { ToolStep } from '@deepseek-ai/dsh-tools/pipeline'

/** Coordinates shared by every attempt of a step. */
export type StepPosition = Readonly<SessionEventMap['step/start']>

/** A committed request travels with its adapter and the exact tool definitions it declared. */
export interface ModelAttempt {
  readonly position: StepPosition
  readonly request: GenerateOptions & { readonly signal: AbortSignal }
  readonly preparedCall: PreparedLlmCall | undefined
  readonly toolStep: ToolStep
}

/** A completed step can close the turn. A tool continuation still owes a model request. */
export type StepEndReason = Extract<TurnEndReason, { kind: 'completed' | 'max-tokens' }>
