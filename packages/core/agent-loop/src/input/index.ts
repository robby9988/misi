/** Admit one step's input and construct each model request from the committed session. @module */
import type { Context } from '@deepseek-ai/cordis'
import { assembleContextFor } from '@deepseek-ai/dsh-agent'
import type { Agent, AgentEventDispatch, ModelSelection, PreStepDecision } from '@deepseek-ai/dsh-agent'
import { LlmError } from '@deepseek-ai/dsh-llm'
import type { LlmCallConfig, PreparedLlmCall } from '@deepseek-ai/dsh-llm'
import type { UserMessage } from '@deepseek-ai/dsh-session'
import { renderContextSections, type PromptAssembly } from '@deepseek-ai/dsh-system-prompt'
import { ToolStep } from '@deepseek-ai/dsh-tools/pipeline'
import { deepFreeze } from '@deepseek-ai/dsh-util-values'
import type { ModelAttempt, StepPosition } from '../step.ts'
import { captureDeclarations } from '../bindings.ts'
import { RequestHistory } from './request-history.ts'
import { RuntimeContextProjection } from './runtime-context.ts'

/** The accepted messages, sources, model and tools are shared by all attempts of this step. */
export type StepInput = Extract<PreStepDecision, { kind: 'enter' }> & {
  readonly position: StepPosition
  readonly signal: AbortSignal
  readonly assembly: PromptAssembly
  readonly selection: Readonly<ModelSelection>
  readonly toolStep: ToolStep
}

interface CallBinding {
  readonly config: LlmCallConfig
  readonly preparedCall: PreparedLlmCall | undefined
}

/** Owns input admission and request history for one attached Agent. */
export class ModelInput {
  private readonly runtimeContext: RuntimeContextProjection
  private readonly history: RequestHistory

  constructor(
    private readonly loopCtx: Context,
    private readonly agent: Agent,
    private readonly dispatch: AgentEventDispatch,
  ) {
    this.history = new RequestHistory(agent.session)
    this.runtimeContext = new RuntimeContextProjection(agent.ctx, agent.session)
  }

  /**
   * Capture model selection and tools before plugins decide whether to enter the step.
   * @param position - proposed turn and step.
   * @param claimed - messages claimed from the inbox.
   * @param signal - cancellation for the owning turn.
   * @returns a rejection or the input retained across retries.
   */
  async prepareStep(position: StepPosition, claimed: UserMessage[], signal: AbortSignal): Promise<StepInput | { kind: 'reject' }> {
    const selection = this.agent.model.current()
    if (selection === undefined) {
      throw new Error(`agent "${this.agent.id}" has no provider/model: set AgentOptions.provider and AgentOptions.model or record a model selection`)
    }
    const toolStep = ToolStep.capture(this.loopCtx.tools, this.agent)
    captureDeclarations(this.loopCtx.tools, toolStep)
    const assembly = await this.loopCtx.systemPrompt.assemble({
      ...assembleContextFor(this.agent, signal), modelSelection: selection, toolStep,
    })
    signal.throwIfAborted()
    const decision = await this.dispatch.waterfall(
      'agent/pre-step', { messages: claimed, ...position, signal, modelSelection: selection, toolStep },
      (): Promise<PreStepDecision> => {
        const sections = renderContextSections(assembly)
        const context = this.runtimeContext.project(sections)
        return Promise.resolve<PreStepDecision>({
          kind: 'enter',
          messages: context === undefined ? claimed : [...claimed, context],
        })
      },
    )
    signal.throwIfAborted()
    if (decision.kind === 'reject') return decision
    return { ...decision, position, signal, assembly, selection, toolStep }
  }

  /**
   * Bind the adapter before admitting any messages for this attempt.
   * @param input - step whose route and effort constrain the request controls.
   * @returns the resolved configuration and its adapter, or a middleware-only route.
   */
  async prepareCall(input: StepInput): Promise<CallBinding> {
    const { position: { turn, step }, selection, signal } = input
    const persisted = this.history.proposal(this.agent.options.maxTokens)
    const { provider: _provider, model: _model, reasoningEffort: _effort, ...controls } = persisted
    const seedConfig = deepFreeze(structuredClone({ ...controls, ...selection }))
    const proposedConfig = await this.dispatch.waterfall(
      'agent/request', { turn, step, signal },
      () => Promise.resolve(seedConfig),
    )
    signal.throwIfAborted()
    if (proposedConfig.provider !== selection.provider || proposedConfig.model !== selection.model) {
      throw new Error(`agent "${this.agent.id}": agent/request proposed "${proposedConfig.provider}/${proposedConfig.model}" after step preparation fixed "${selection.provider}/${selection.model}"; use agent.model.select() before step preparation`)
    }
    if (proposedConfig.reasoningEffort !== selection.reasoningEffort) {
      throw new Error(`agent "${this.agent.id}": agent/request proposed reasoning effort "${proposedConfig.reasoningEffort ?? 'adapter default'}" after step preparation fixed "${selection.reasoningEffort ?? 'adapter default'}"; use agent.model.select() before step preparation`)
    }
    let config: LlmCallConfig
    let preparedCall: PreparedLlmCall | undefined
    try {
      preparedCall = await this.loopCtx.llm.prepareCall(proposedConfig, signal)
      config = preparedCall.config
    } catch (error: unknown) {
      // Middleware may serve an unregistered route; terminal dispatch still requires an adapter.
      if (!(error instanceof LlmError) || error.code !== 'NO_ADAPTER') throw error
      config = proposedConfig
    }
    signal.throwIfAborted()
    return { config, preparedCall }
  }

  /**
   * Refresh dynamic context on every attempt and admit the claimed messages once.
   * @param input - accepted step.
   * @param binding - controls and adapter resolved for this attempt.
   * @param firstAttempt - whether this attempt admits the step's user messages.
   * @returns the frozen request with its dispatch information.
   */
  commit(input: StepInput, binding: CallBinding, firstAttempt: boolean): ModelAttempt {
    const { assembly, position, signal, toolStep } = input
    const { turn, step } = position
    const { session } = this.agent
    const currentContext = this.loopCtx.systemPrompt.refreshContext(assembly, {
      ...assembleContextFor(this.agent, signal), modelSelection: input.selection,
    })
    const sections = renderContextSections(currentContext)
    const context = this.runtimeContext.project(sections)
    signal.throwIfAborted()
    const startsRequestSeries = firstAttempt && input.startsRequestSeries === true
    let contextAdmitted = false
    // A retry writes only the rebuild that an intervening compaction requires.
    for (const { message, intent } of assembly.systemUpdates(!firstAttempt)) {
      session.append('system/message', { turn, step, message }, intent)
    }
    if (firstAttempt) {
      for (const message of input.messages) {
        if (message.source.kind === 'runtime-context') {
          if (context !== undefined && !contextAdmitted) {
            session.append('user/message', context, { surfaceOp: 'append' })
            contextAdmitted = true
          }
        } else {
          session.append('user/message', message, { surfaceOp: 'append' })
        }
      }
    }
    if (context !== undefined && !contextAdmitted) {
      session.append('user/message', context, { surfaceOp: 'append' })
    }
    const { config, preparedCall } = binding
    const request = this.history.build(config, preparedCall, assembly.tools, position, startsRequestSeries, signal)
    return { position, request, toolStep, preparedCall }
  }
}
