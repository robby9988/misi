/** Request headers, tool updates, context metadata, and the immutable history sent to the adapter. @module */
import { callConfigEquals, createDeveloperMessage, markAgentLoopRequest } from '@deepseek-ai/dsh-llm'
import type { GenerateOptions, LlmCallConfig, Message, PreparedLlmCall, ToolSchema } from '@deepseek-ai/dsh-llm'
import { canonicalHeader, headerEquals } from '@deepseek-ai/dsh-session'
import type { EpochHeader, RequestContext, Session, SessionSeq } from '@deepseek-ai/dsh-session'
import { deepFreeze } from '@deepseek-ai/dsh-util-values'
import type { ModelAttempt, StepPosition } from '../step.ts'

/** Fast equality when every tool schema carries the exact already-frozen parameter reference. */
function sameToolSchemasByRef(
  a: readonly ToolSchema[] | undefined,
  b: readonly ToolSchema[] | undefined,
): boolean {
  if (a === b) return true
  const left = a ?? []
  const right = b ?? []
  if (left.length !== right.length) return false
  for (let index = 0; index < left.length; index += 1) {
    const leftTool = left[index] as ToolSchema
    const rightTool = right[index] as ToolSchema
    if (
      leftTool.name !== rightTool.name
      || leftTool.description !== rightTool.description
      || leftTool.deferLoading !== rightTool.deferLoading
      || leftTool.parameters !== rightTool.parameters
    ) return false
  }
  return true
}

/** Remove adapter-derived values before plugins propose the next request config. */
function requestProposal(header: EpochHeader): LlmCallConfig {
  if (header.adapterDefaults === undefined) return header.config
  const proposal = { ...header.config }
  if (header.adapterDefaults.reasoningEffort === true) delete proposal.reasoningEffort
  if (header.adapterDefaults.maxTokens === true) delete proposal.maxTokens
  return proposal
}

/** An attachment starts a new header even when the restored request is identical. */
export class RequestHistory {
  private requestHeaderLogged = false
  private requestSurfaceGeneration: number
  private readonly frozenMessages = new WeakSet<Message>()
  private readonly frozenParameters = new WeakSet<object>()
  private frozenPrefix?: { generation: number; length: number }
  private lastHeader?: {
    readonly baseline: EpochHeader
    readonly config: LlmCallConfig
    readonly adapterDefaults: EpochHeader['adapterDefaults']
    readonly tools: ToolSchema[] | undefined
  }

  constructor(private readonly session: Session) {
    this.requestSurfaceGeneration = session.surface.contentGeneration
  }

  /**
   * Seed controls from Agent options until this attachment records a header.
   * @param maxTokens - initial output-token cap, if configured.
   * @returns the controls to carry into the next request proposal.
   */
  proposal(maxTokens: number | undefined): Partial<LlmCallConfig> {
    if (!this.requestHeaderLogged) return maxTokens === undefined ? {} : { maxTokens }
    // oxlint-disable-next-line typescript/no-non-null-assertion -- this attachment already committed a header
    return requestProposal(this.session.requestHeader()!)
  }

  /**
   * Record the resolved envelope before deriving the immutable request from the session.
   * @param config - model and resolved controls for this attempt.
   * @param preparedCall - provider defaults and context facts, if the route has an adapter.
   * @param tools - schemas assembled for the step.
   * @param position - turn and step receiving tool declaration changes.
   * @param startsRequestSeries - whether admission requested a new message series.
   * @param signal - live cancellation for the turn.
   * @returns the exact request for dispatch.
   */
  build(
    config: LlmCallConfig,
    preparedCall: PreparedLlmCall | undefined,
    tools: GenerateOptions['tools'] & object,
    position: StepPosition,
    startsRequestSeries: boolean,
    signal: AbortSignal,
  ): ModelAttempt['request'] {
    const { session } = this
    const surfaceGeneration = session.surface.contentGeneration
    const header = canonicalHeader({
      config,
      ...preparedCall === undefined ? {} : { adapterDefaults: preparedCall.adapterDefaults },
      ...tools.length > 0 ? { tools } : {},
    })
    const baseline = session.requestHeader()
    const startsSeries = startsRequestSeries
      || this.requestSurfaceGeneration !== surfaceGeneration
    const matchedLast = baseline !== undefined
      && this.lastHeader !== undefined
      && this.lastHeader.baseline === baseline
      && callConfigEquals(this.lastHeader.config, header.config)
      && this.lastHeader.adapterDefaults?.reasoningEffort === header.adapterDefaults?.reasoningEffort
      && this.lastHeader.adapterDefaults?.maxTokens === header.adapterDefaults?.maxTokens
      && sameToolSchemasByRef(this.lastHeader.tools, header.tools)
    let headerSeq: SessionSeq | undefined
    if (!this.requestHeaderLogged) {
      // Compaction during the first resumed pre-step must still mark a new series.
      headerSeq = session.append('request/header', {
        header,
        reason: baseline === undefined ? 'initial' : 'resume',
        ...startsSeries ? { startsSeries: true } : {},
      }).seq
      this.requestHeaderLogged = true
    } else if (baseline === undefined || (!matchedLast && !headerEquals(baseline, header))) {
      headerSeq = session.append('request/header', {
        header,
        reason: 'change',
        ...startsSeries ? { startsSeries: true } : {},
      }).seq
    } else if (startsSeries) {
      session.append('request/header', { header, reason: 'series' })
    }
    if (baseline !== undefined && headerSeq !== undefined) {
      const previousNames = new Set(baseline.tools?.map(tool => tool.name))
      const currentNames = new Set(tools.map(tool => tool.name))
      const additions = tools.filter(tool => !previousNames.has(tool.name))
        .map(tool => ({ type: 'tool-addition' as const, toolName: tool.name }))
      const removals = (baseline.tools ?? []).filter(tool => !currentNames.has(tool.name))
        .map(tool => ({ type: 'tool-removal' as const, toolName: tool.name }))
      if (additions.length > 0 || removals.length > 0) {
        session.append('developer/message', {
          ...position,
          message: createDeveloperMessage({ source: { kind: 'tool-registry' }, content: [...additions, ...removals] }),
          ...additions.length > 0 ? { headerSeq } : {},
        }, { surfaceOp: 'append' })
      }
    }
    this.requestSurfaceGeneration = surfaceGeneration

    const contextWindow = preparedCall?.context?.contextWindow
    const systemPromptUpdate = preparedCall?.systemPromptUpdate
    const requestContext: RequestContext = {
      provider: config.provider,
      model: config.model,
      ...contextWindow === undefined ? {} : { contextWindow },
      ...systemPromptUpdate === undefined ? {} : { systemPromptUpdate },
    }
    const previousContext = session.requestContext()
    if (previousContext?.provider !== requestContext.provider
      || previousContext.model !== requestContext.model
      || previousContext.contextWindow !== requestContext.contextWindow
      || previousContext.systemPromptUpdate !== requestContext.systemPromptUpdate) {
      session.append('request/context', requestContext)
    }
    signal.throwIfAborted()

    // canonicalHeader is shallow; append logs a detached snapshot, not these local values.
    deepFreeze(header.config)
    if (header.adapterDefaults !== undefined) deepFreeze(header.adapterDefaults)
    let frozenTools: ToolSchema[] | undefined
    if (header.tools !== undefined) {
      if (matchedLast && this.lastHeader?.tools !== undefined) {
        frozenTools = this.lastHeader.tools
      } else {
        for (const tool of header.tools) {
          if (!this.frozenParameters.has(tool.parameters)) {
            deepFreeze(tool.parameters)
            this.frozenParameters.add(tool.parameters)
          }
          Object.freeze(tool)
        }
        Object.freeze(header.tools)
        frozenTools = header.tools
      }
    }
    const currentBaseline = session.requestHeader()
    /* v8 ignore else -- a header was committed above or already existed in the session */
    if (currentBaseline !== undefined) {
      this.lastHeader = {
        baseline: currentBaseline,
        config: header.config,
        adapterDefaults: header.adapterDefaults,
        tools: frozenTools,
      }
    }
    // Session extends the derived array within a generation. Empty surface nodes consume no message slot.
    const generation = session.surface.contentGeneration
    const boundaryMessages = session.deriveMessages()
    const start = this.frozenPrefix?.generation === generation ? this.frozenPrefix.length : 0
    for (let index = start; index < boundaryMessages.length; index++) {
      // oxlint-disable-next-line typescript/no-non-null-assertion -- derived histories are dense
      const message = boundaryMessages[index]!
      if (this.frozenMessages.has(message)) continue
      deepFreeze(message)
      this.frozenMessages.add(message)
    }
    Object.freeze(boundaryMessages)
    this.frozenPrefix = { generation, length: boundaryMessages.length }
    return markAgentLoopRequest(Object.freeze({
      ...header.config,
      messages: boundaryMessages,
      toolHistory: session.toolHistory(),
      ...frozenTools !== undefined ? { tools: frozenTools } : {},
      sessionId: session.id,
      signal,
    }))
  }
}
