/** Process-local assistant attempt framing and durable stream accumulation. @module */

import { brandString } from '@deepseek-ai/dsh-brand'
import {
  AssistantStreamAccumulator,
  BlockAssembler,
  createAssistantMessage,
  type AssistantMessage,
  type GenerateOptions,
  type LlmAttemptId,
  type AssistantStreamRecord,
  type ContentBlock,
  type FinishReason,
  type StreamChunk,
} from '@deepseek-ai/dsh-llm'
import type { AssistantStreamFrame } from '@deepseek-ai/dsh-agent'
import type { Session, SessionEventMap, SessionSeq } from '@deepseek-ai/dsh-session'

/** Folds one model attempt into one compact stream plus ordered transient frames. */
export class AssistantStreamAttempt {
  private readonly accumulator = new AssistantStreamAccumulator()
  private readonly assembler = new BlockAssembler()
  private index = 0
  private terminal = false
  /** Attempt identity unique within this Agent lifecycle. */
  readonly attemptId: LlmAttemptId

  /** Whether this started attempt has emitted its terminal frame. */
  get ended(): boolean { return this.terminal }

  /**
   * @param session - log receiving the final message or attempt.
   * @param attempt - attached-Session-local attempt counter.
   * @param nextRevision - allocates the next emitted frame revision.
   * @param turn - durable turn owning the request.
   * @param step - durable step owning the request.
   * @param emit - agent-scoped notification publisher.
   */
  constructor(
    private readonly session: Session,
    attempt: number,
    private readonly nextRevision: () => number,
    readonly turn: number,
    readonly step: number,
    private readonly emit: (frame: AssistantStreamFrame) => void,
  ) {
    this.attemptId = brandString<LlmAttemptId>(`${session.id}:${attempt}`)
  }

  /** Publish the opening marker before the first delivered chunk. */
  start(): void {
    this.emit({
      type: 'start',
      attemptId: this.attemptId,
      revision: this.nextRevision(),
      turn: this.turn,
      step: this.step,
    })
  }

  /** Snapshot one chunk once, then feed durable compaction, assembly, and live publication. */
  push(chunk: StreamChunk): void {
    const timed = this.accumulator.push({ time: Date.now(), chunk })
    this.assembler.push(timed.chunk)
    this.emit({
      type: 'chunk',
      attemptId: this.attemptId,
      revision: this.nextRevision(),
      index: this.index++,
      time: timed.time,
      chunk: timed.chunk,
    })
  }

  /** Record an unsuccessful attempt without admitting a reply to model history. */
  commitAttempt(): void {
    this.settle('assistant/attempt', () => this.session.append('assistant/attempt', {
      turn: this.turn, step: this.step, stream: this.stream,
    }).seq)
  }

  /**
   * Commit the response before publishing its end frame or dispatching any calls.
   * @param request - source provider and model.
   * @param content - complete response or its visible prefix after cancellation.
   * @param interrupted - whether cancellation cut the stream short.
   * @returns the committed response whose blocks determine the next action.
   */
  commitMessage(request: GenerateOptions, content: ContentBlock[], interrupted: boolean): AssistantMessage {
    const { replayState, usage } = this.assembler
    const message = createAssistantMessage({
      content,
      source: {
        provider: request.provider,
        model: request.model,
        ...replayState === undefined ? {} : { replayState },
      },
    })
    this.settle('assistant/message', () => this.session.append('assistant/message', {
      turn: this.turn,
      step: this.step,
      message,
      ...interrupted ? { interrupted: true as const } : {},
      ...usage === undefined ? {} : { usage },
      stream: this.stream,
    }, { surfaceOp: 'append' }).seq)
    return message
  }

  /** Publish terminal settlement only after the corresponding event commits. */
  private settle(
    eventType: 'assistant/message' | 'assistant/attempt',
    append: () => SessionSeq,
  ): void {
    let seq: SessionSeq
    try {
      seq = append()
    } catch (error: unknown) {
      this.abandon()
      throw error
    }
    this.terminal = true
    this.emit({
      type: 'end',
      attemptId: this.attemptId,
      revision: this.nextRevision(),
      index: this.index,
      outcome: { kind: 'committed', eventType, seq },
    })
  }

  /** Publish abandonment when no durable attempt event can be committed. */
  abandon(): void {
    this.terminal = true
    this.emit({
      type: 'end',
      attemptId: this.attemptId,
      revision: this.nextRevision(),
      index: this.index,
      outcome: { kind: 'abandoned' },
    })
  }

  /** Exact compact stream for the final durable event. */
  private get stream(): SessionEventMap['assistant/attempt']['stream'] {
    return [...this.accumulator.snapshot()] as AssistantStreamRecord[]
  }

  /** Canonical completed-message blocks from the same chunks. */
  blocks(): ContentBlock[] {
    return this.assembler.blocks()
  }

  /** Safe visible prefix when cancellation interrupts the attempt. */
  interruptedBlocks(): ContentBlock[] {
    return this.assembler.interruptedBlocks()
  }

  /** Terminal reason, defaulting to stop when the stream omitted one. */
  get finish(): FinishReason {
    return this.assembler.finish
  }
}
