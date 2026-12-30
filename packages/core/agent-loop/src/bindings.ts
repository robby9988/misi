/** Host-only evidence for model self-use, assistant requests and mechanical dispatch. @module */
import { randomUUID } from 'node:crypto'
import type { Disposable } from '@deepseek-ai/cordis'
import type { Agent } from '@deepseek-ai/dsh-agent'
import type { LlmAttemptId, ModelBinding, ToolCallBlock } from '@deepseek-ai/dsh-llm'
import type { SessionSeq } from '@deepseek-ai/dsh-session'
import type { ToolProvisionPath, ToolsService, ToolStep } from '@deepseek-ai/dsh-tools'
import { traceToolBindings, type ToolBinding } from '@deepseek-ai/dsh-tools/pipeline'
import type { ModelAttempt } from './step.ts'

const runtime = randomUUID()
const observers = new WeakMap<Agent, Set<TaskBinding[]>>()
const declarations = new WeakMap<ToolStep, ToolProvisionPath[]>()
type Request = Pick<ToolCallBlock, 'id' | 'name'>

/** One observed attempt, including only identities and dispatch facts. */
export interface TaskBinding {
  readonly runtime: string
  readonly session: Agent['id']
  readonly attempt: LlmAttemptId
  readonly seq: SessionSeq | undefined
  readonly position: ModelAttempt['position']
  readonly observation: ModelAttempt['toolStep']['observation']
  readonly declarations: readonly ToolProvisionPath[] | undefined
  readonly model: {
    readonly provider: string
    readonly model: string
    readonly adapter: ModelBinding | undefined
    readonly selfUse: 'inference' | 'unknown'
    readonly requests: readonly Request[]
  }
  /** Final assistant requests after middleware, including requests never dispatched. */
  readonly requests: readonly Request[]
  /** Attribution requires an unambiguous name and call identity at both observations. */
  readonly uses: readonly {
    readonly callId: ToolBinding['callId']
    readonly consumer: 'model' | 'program' | 'unknown'
    readonly provider: ToolBinding['paths'][number]['registration'] | undefined
  }[]
  readonly dispatches: readonly ToolBinding[]
}

function uses(
  dispatches: readonly ToolBinding[], adapter: readonly Request[], committed: readonly Request[],
): TaskBinding['uses'] {
  const emitted = Map.groupBy(adapter, call => call.id)
  const requested = Map.groupBy(committed, call => call.id)
  const entries = Map.groupBy(dispatches, call => call.callId)
  return dispatches.map(({ callId, name, consumer, identity, paths }) => {
    const source = emitted.get(callId)
    const final = requested.get(callId)
    const matched = source?.length === 1 && source[0]?.name === name
      && final?.length === 1 && final[0]?.name === name && entries.get(callId)?.length === 1
    return {
      callId, consumer: consumer === 'program' ? 'program' : matched ? 'model' : 'unknown',
      provider: identity === 'exact' ? paths[0]?.registration : undefined,
    }
  })
}

/**
 * Snapshot admitted root installations before pre-step listeners can replace them.
 * @param tools - Registry that supplied the step.
 * @param step - Exact step shared across attempts.
 */
export function captureDeclarations(tools: ToolsService, step: ToolStep): void {
  if (!observers.has(step.agent)) return
  try {
    const visible = tools.inspectProvisionPaths(step.agent, step).filter(path => path.declared && path.visibility === 'visible')
    declarations.set(step, structuredClone(visible))
  } catch {
    // An optional listing failure leaves the declaration observation absent.
    return
  }
}

/**
 * Collect completed attempts for one Agent. Drain regularly and dispose when observation ends.
 * @param agent - Exact live Agent, excluding siblings, children and subsequent restorations.
 * @returns A drainable local trace owned by the Agent context.
 */
export function observeTaskBindings(agent: Agent): { drain: () => TaskBinding[]; dispose: Disposable<Promise<void>> } {
  const records: TaskBinding[] = []
  const dispose = agent.ctx.effect(() => {
    const streams = observers.get(agent) ?? new Set<TaskBinding[]>()
    streams.add(records)
    observers.set(agent, streams)
    return () => {
      streams.delete(records)
      if (!streams.size) observers.delete(agent)
    }
  }, 'agentLoop.observeTaskBindings()')
  return { drain: () => records.splice(0), dispose }
}

/**
 * Open one attempt-local recording only for observers present at admission.
 * @param attempt - Committed input and exact registration-bound adapter call.
 * @param id - Attempt in this Agent lifetime.
 * @returns A recorder closed after tool settlement, or undefined without observers.
 */
export function beginAttemptTrace(attempt: ModelAttempt, id: LlmAttemptId) {
  const { toolStep, preparedCall, request, position } = attempt
  const streams = observers.get(toolStep.agent)
  if (!streams) return
  const recipients = [...streams]
  const tools = traceToolBindings(toolStep)
  const modelRequests = preparedCall?.observeRequests?.()
  const requests: Request[] = []
  let seq: SessionSeq | undefined
  return {
    committed(value: SessionSeq) { seq = value },
    requested(calls: readonly ToolCallBlock[]) {
      for (const { id, name } of calls) requests.push({ id, name })
    },
    [Symbol.dispose]() {
      tools[Symbol.dispose]()
      const adapter = preparedCall?.binding
      const emitted = modelRequests?.() ?? []
      const dispatches = tools.snapshot()
      const binding: TaskBinding = {
        runtime, session: toolStep.agent.id, attempt: id, seq, position, observation: toolStep.observation,
        declarations: declarations.get(toolStep),
        model: {
          provider: request.provider, model: request.model, adapter,
          selfUse: adapter?.entered ? 'inference' : 'unknown',
          requests: emitted,
        },
        requests, dispatches, uses: uses(dispatches, emitted, requests),
      }
      for (const recipient of recipients) {
        if (streams.has(recipient)) recipient.push(structuredClone(binding))
      }
    },
  }
}
