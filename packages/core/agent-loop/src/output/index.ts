/** Consume one model attempt, settle its stream and execute its structured tool calls. @module */
import type { Context } from '@deepseek-ai/cordis'
import type { Agent, AgentEventDispatch, RequestErrorAction } from '@deepseek-ai/dsh-agent'
import { LlmError } from '@deepseek-ai/dsh-llm'
import type { ModelAttempt, StepEndReason } from '../step.ts'
import { AssistantStreamAttempt } from './assistant-stream.ts'
import { AttemptPrefetcher } from './prefetch.ts'
import { executeToolCalls, prefetchToolCall } from './tool-calls.ts'
import { beginAttemptTrace } from '../bindings.ts'

/** One Agent owns the live frame sequence across steps and retries. */
export class ModelOutput {
  private assistantStreamRevision = 0
  private assistantAttemptCounter = 0

  constructor(
    private readonly loopCtx: Context,
    private readonly agent: Agent,
    private readonly dispatch: AgentEventDispatch,
  ) {}

  /**
   * Dispatch the bound request and commit its response before tool execution.
   * @param attempt - request and tool definitions admitted together.
   * @returns a retry decision, a step ending, or null when tool results need another step.
   */
  async consume(attempt: ModelAttempt): Promise<StepEndReason | { kind: 'retry' } | null> {
    const { position, request, preparedCall } = attempt
    const { turn, step } = position
    const { signal } = request
    const { session } = this.agent
    const live = new AssistantStreamAttempt(
      session,
      ++this.assistantAttemptCounter,
      () => ++this.assistantStreamRevision,
      turn,
      step,
      (frame) => {
        if (frame.type === 'end' && frame.outcome.kind === 'committed') trace?.committed(frame.outcome.seq)
        this.dispatch.emit('agent/assistant-stream', { frame })
      },
    )
    using trace = beginAttemptTrace(attempt, live.attemptId)
    await using prefetcher = this.loopCtx.agentLoop.config.toolPrefetch ? new AttemptPrefetcher(signal) : undefined
    let started = false
    try {
      const stream = preparedCall?.stream(request) ?? this.loopCtx.llm.stream(request)
      signal.throwIfAborted()
      live.start()
      started = true
      for await (const chunk of stream) {
        signal.throwIfAborted()
        live.push(chunk)
        if (prefetcher !== undefined && chunk.type === 'block-end' && chunk.block.type === 'tool-call') {
          try {
            prefetchToolCall(this.loopCtx, attempt, prefetcher, chunk.block)
          } catch (_invalidWarmup) {
            // The ordinary batch reports tool lookup and argument errors.
          }
        }
      }
      signal.throwIfAborted()
    } catch (error: unknown) {
      if (!started) throw error
      try {
        const content = signal.aborted ? live.interruptedBlocks() : []
        if (content.length > 0) live.commitMessage(request, content, true)
        else live.commitAttempt()
      } catch (settlementError: unknown) {
        if (!live.ended) live.abandon()
        throw new AggregateError(
          [error, settlementError],
          'Assistant stream failed and its durable settlement was rejected',
          { cause: error },
        )
      }
      throw error
    }
    try {
      const finish = live.finish
      if (finish.kind === 'error' || finish.kind === 'aborted') {
        prefetcher?.dispose()
        live.commitAttempt()
        const action = await this.dispatch.waterfall(
          'agent/request-error', {
            turn,
            step,
            provider: request.provider,
            failure: finish.failure,
            retryPolicy: preparedCall?.retryPolicy,
            signal,
          },
          () => Promise.resolve<RequestErrorAction>(undefined),
        )
        signal.throwIfAborted()
        if (action?.kind !== 'retry') {
          throw LlmError.fromFailure(finish.failure)
        }
        return action
      }

      const message = live.commitMessage(request, live.blocks(), false)
      const toolCalls = message.content.filter(block => block.type === 'tool-call')
      trace?.requested(toolCalls)
      if (finish.kind === 'max-tokens') return { kind: 'max-tokens' }
      if (toolCalls.length === 0) return { kind: 'completed' }
      return await executeToolCalls(this.loopCtx, attempt, toolCalls)
    } catch (error: unknown) {
      if (!live.ended) live.abandon()
      throw error
    }
  }
}
