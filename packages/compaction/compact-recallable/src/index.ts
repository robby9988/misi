/**
 * Prefix-cache-aware recallable compaction backend producing frozen index stubs
 * and a single mutable state checkpoint.
 *
 * @module @deepseek-ai/dsh-compact-recallable
 */

import { Context, Service } from '@deepseek-ai/cordis'
import z from '@deepseek-ai/schemastery'
import {
  AutomaticCompactionEngine,
  ManualCompactionError,
  conversationTarget,
  reservedCompletionTokens,
  routedTarget,
} from '@deepseek-ai/dsh-compaction'
import type { CompactionResult, CompactionTrigger } from '@deepseek-ai/dsh-compaction'
import type { EpochHeader, Session, SessionSeq } from '@deepseek-ai/dsh-session'
import type { ProjectionHandle } from '@deepseek-ai/dsh-session-projection'
import { assertNever } from '@deepseek-ai/dsh-util-values'
import type { Agent } from '@deepseek-ai/dsh-agent'
import type { CommandId } from '@deepseek-ai/dsh-commands/types'
// Type-only: makes optional sibling services available to `ctx.get()`.
import type {} from '@deepseek-ai/dsh-compaction-tool-result-pruner'
import type {} from '@deepseek-ai/dsh-session-query'
import {
  resolveCompactSpec,
  resolveConfig,
  resolveTargetPolicy,
  TargetPressureConfigError,
} from './config.ts'
import { inspectCheckpointPrefix, selectRecallableRange } from './planner.ts'
import { recallableCompactionProjectionDefinition } from './projection.ts'
import type { RecallableCompactionState } from './projection.ts'
import {
  buildStateMessages,
  buildStubMessages,
  runSummaryCall,
} from './summarizer.ts'
import type {
  StateSummarizationInput,
  StubSummarizationInput,
  SummaryResult,
} from './summarizer.ts'
import {
  assertCompactionAvailable,
  runRecallableCompactionPass,
  validateSelectedRange,
} from './transaction.ts'
import type { PassDependencies } from './transaction.ts'
import type {
  ModelRecallableCompactPolicyConfig,
  RecallChunkBudgets,
  RecallableCompactionConfig,
  RecallablePolicyConfig,
  ResolvedRecallableCompactSpec,
  ResolvedRecallableConfig,
  ResolvedRecallableTargetPolicy,
  ResolvedRetention,
} from './types.ts'

export type {
  ModelRecallableCompactPolicyConfig,
  RecallChunkBudgets,
  RecallableCompactionConfig,
  RecallablePolicyConfig,
  ResolvedRecallableCompactSpec,
  ResolvedRecallableConfig,
  ResolvedRecallableTargetPolicy,
  ResolvedRetention,
}

function isRecoveryNeeded(session: Session, state: RecallableCompactionState): boolean {
  const prefix = inspectCheckpointPrefix(session.surface.nodes, state)
  return prefix.hasCommittedStubWithoutState
}

function canBypassThresholdForSeedRecovery(state: RecallableCompactionState): boolean {
  return state.unmatchedCompaction !== null
    && state.latestEndSeedSeq !== null
    && state.latestEndSeedSeq > state.unmatchedCompaction.seq
    && state.latestStateSummarySeq !== null
}

const thresholdRatioSchema = z.number()
const headroomTokensSchema = z.number().step(1).min(0)
const retainRatioSchema = z.number()
const retainTokensSchema = z.number().step(1).min(0)
const summarizationProviderSchema = z.string()
const summarizationModelSchema = z.string()
const maxTokensSchema = z.number().step(1).min(1)
const compactionRetriesSchema = z.number().step(1).min(0)
const maxOverflowRetriesSchema = z.number().step(1).min(0)
const chunkTokensSchema = z.number().step(1).min(256)
const stubTokensSchema = z.number().step(1).min(64)
const stateMaxTokensSchema = z.number().step(1).min(128)
const recentStubsContextSchema = z.number().step(1).min(0)

const modelPolicy: z<ModelRecallableCompactPolicyConfig> = z.object({
  provider: z.string().required(),
  model: z.string().required(),
  thresholdRatio: thresholdRatioSchema,
  headroomTokens: headroomTokensSchema,
  retainRatio: retainRatioSchema,
  retainTokens: retainTokensSchema,
  summarizationProvider: summarizationProviderSchema,
  summarizationModel: summarizationModelSchema,
  maxTokens: maxTokensSchema,
  compactionRetries: compactionRetriesSchema,
  maxOverflowRetries: maxOverflowRetriesSchema,
  chunkTokens: chunkTokensSchema,
  stubTokens: stubTokensSchema,
  stateMaxTokens: stateMaxTokensSchema,
  recentStubsContext: recentStubsContextSchema,
})

/**
 * Prefix-cache-aware compaction backend splitting history into frozen index
 * stubs (`[checkpoint c<seq>: ...]`) plus one mutable working-memory state
 * checkpoint (`[state checkpoint c<seq>: ...]`).
 */
export class RecallableCompactionEngine extends AutomaticCompactionEngine<Agent> {
  static inject = ['llm', 'tokenMeter', 'sessions', 'sessionProjections', 'sessionQuery']

  static Config: z<RecallableCompactionConfig> = z.object({
    thresholdRatio: thresholdRatioSchema,
    headroomTokens: headroomTokensSchema,
    retainRatio: retainRatioSchema,
    retainTokens: retainTokensSchema,
    summarizationProvider: summarizationProviderSchema,
    summarizationModel: summarizationModelSchema,
    maxTokens: maxTokensSchema,
    compactionRetries: compactionRetriesSchema,
    maxOverflowRetries: maxOverflowRetriesSchema,
    chunkTokens: chunkTokensSchema,
    stubTokens: stubTokensSchema,
    stateMaxTokens: stateMaxTokensSchema,
    recentStubsContext: recentStubsContextSchema,
    modelPolicies: z.array(modelPolicy),
    auto: z.boolean(),
  })

  /** Resolved and validated compaction configuration. */
  readonly config: ResolvedRecallableConfig

  private recallProjection!: Promise<ProjectionHandle<RecallableCompactionState>>

  constructor(ctx: Context, config: RecallableCompactionConfig = {}) {
    super(ctx)
    this.config = resolveConfig(config)
  }

  /** Register the recallable-compaction projection and automatic listeners during service init. */
  protected async [Service.init](): Promise<void> {
    this.recallProjection = this.ctx.sessionProjections.register(recallableCompactionProjectionDefinition)
    await this.recallProjection
    if (this.config.auto) this._registerAutomaticCompaction()
  }

  protected override maxOverflowRetries(target: Pick<EpochHeader['config'], 'provider' | 'model'>): number {
    return resolveTargetPolicy(this.config, target).maxOverflowRetries
  }

  private _registerAutomaticCompaction(): void {
    const automatic = this.automaticListeners('recallable compaction')
    this.ctx.on('agent/pre-step', automatic.preStep)
    this.ctx.on('agent/status', automatic.onStatus)
    this.ctx.on('session/event', automatic.onSessionEvent)
    this.ctx.on('agent/request-error', automatic.requestError)
  }

  /**
   * Summarize one frozen index stub chunk. Override in tests or custom
   * subclasses to substitute template or remote summarization.
   * @param input - layered stub prompt inputs.
   * @param agent - owner agent.
   * @param signal - optional cancellation signal.
   * @returns safe text summary blocks and call envelope.
   */
  protected async summarizeStub(
    input: StubSummarizationInput,
    agent: Agent,
    signal?: AbortSignal,
  ): Promise<SummaryResult> {
    const state = (await this.recallProjection).stateOf(agent.session)
    const target = conversationTarget(agent, state.answeredRoute)
    const policy = target === undefined ? this.config : resolveTargetPolicy(this.config, target)
    return runSummaryCall(this.ctx, policy, buildStubMessages(input), policy.maxTokens, agent, target, signal)
  }

  /**
   * Summarize the mutable working-memory state checkpoint. Override in tests
   * or custom subclasses to substitute template or remote summarization.
   * @param input - prior state checkpoint text and newly staled events.
   * @param agent - owner agent.
   * @param signal - optional cancellation signal.
   * @returns safe text summary blocks and call envelope.
   */
  protected async summarizeState(
    input: StateSummarizationInput,
    agent: Agent,
    signal?: AbortSignal,
  ): Promise<SummaryResult> {
    const state = (await this.recallProjection).stateOf(agent.session)
    const target = conversationTarget(agent, state.answeredRoute)
    const policy = target === undefined ? this.config : resolveTargetPolicy(this.config, target)
    return runSummaryCall(this.ctx, policy, buildStateMessages(input), policy.maxTokens, agent, target, signal)
  }

  /**
   * Consider automatic recallable compaction for pressure or context overflow.
   * @param agent - agent owning the target session.
   * @param trigger - pressure check or provider-confirmed context overflow.
   * @param signal - live turn cancellation signal.
   * @returns the latest committed result, or `null` when skipped or deferred by the inflation guard.
   */
  override async compactIfNeeded(
    agent: Agent,
    trigger: CompactionTrigger,
    signal: AbortSignal,
  ): Promise<CompactionResult | null> {
    const header = agent.session.requestHeader()
    if (header === undefined || routedTarget(agent.session) === undefined) return null
    switch (trigger) {
      case 'pressure':
        return this.compactPressure(agent, header, signal, false)
      case 'context-overflow': {
        const handle = await this.recallProjection
        const state = handle.stateOf(agent.session)
        const recoveryMode = isRecoveryNeeded(agent.session, state)
        assertCompactionAvailable(agent.session, state, recoveryMode, 'context-overflow compaction')
        this.ctx.get('toolResultPruner')?.pruneSession(agent.session)
        const measurement = this.ctx.tokenMeter.measure(agent.session)
        const range = selectRecallableRange(agent.session, measurement, 0, state)
        if (range === null) return null
        const policy = resolveTargetPolicy(this.config, header.config)
        return runRecallableCompactionPass(
          this.passDependencies(handle),
          agent.session,
          range,
          agent,
          {
            owner: 'current-turn',
            stability: 'whole-surface',
            singleNodeState: false,
            allowDeferOnGuard: true,
            recoveryMode,
            budgets: this.budgetsOf(policy),
          },
          signal,
        )
      }
      /* v8 ignore next -- closed-union exhaustiveness guard */
      default:
        assertNever(trigger, 'compaction trigger')
    }
  }

  protected override async compactPressure(
    agent: Agent,
    header: EpochHeader,
    signal: AbortSignal,
    requireBelowThreshold: boolean,
  ): Promise<CompactionResult | null> {
    const target = header.config
    const policy = resolveTargetPolicy(this.config, target)
    const meter = this.ctx.tokenMeter
    const handle = await this.recallProjection
    let measurement = meter.measure(agent.session, header)
    const prune = this.ctx.get('toolResultPruner')
    const info = await this.ctx.llm.resolveModelInfo(target.provider, target.model, signal)
    const state = handle.stateOf(agent.session)
    const recoveryMode = isRecoveryNeeded(agent.session, state)
    assertCompactionAvailable(agent.session, state, recoveryMode, 'automatic pressure compaction')

    const targetKey = `${target.provider}/${target.model}`
    if (info.context === undefined) {
      throw new TargetPressureConfigError(
        targetKey,
        `compact-recallable: no context capacity for ${targetKey}; configure contextWindow on that adapter model`,
      )
    }
    const spec = resolveCompactSpec(
      policy,
      info.context.contextWindow,
      reservedCompletionTokens(header, info.defaultMaxTokens),
    )
    const seedRecovery = canBypassThresholdForSeedRecovery(state)
    if (measurement.totalTokens < spec.thresholdTokens && !recoveryMode && !seedRecovery) return null

    if (prune !== undefined && !recoveryMode && !seedRecovery) {
      prune.pruneSession(agent.session)
      measurement = meter.measure(agent.session, header)
      if (measurement.totalTokens < spec.thresholdTokens) return null
    }

    let result: CompactionResult | null = null
    for (let attempt = 0; attempt <= spec.compactionRetries; attempt += 1) {
      const currentState = handle.stateOf(agent.session)
      const currentRecovery = isRecoveryNeeded(agent.session, currentState)
      const currentSeedRecovery = canBypassThresholdForSeedRecovery(currentState)
      const retainTokens = currentRecovery ? 0 : spec.retainTokens
      const range = selectRecallableRange(agent.session, measurement, retainTokens, currentState)
      if (range === null) {
        if (result === null && !requireBelowThreshold) return null
        throw new Error(
          'no safe compaction range can reduce context below threshold '
          + `(${measurement.totalTokens} estimated tokens >= threshold ${spec.thresholdTokens})`,
        )
      }
      const passResult = await runRecallableCompactionPass(
        this.passDependencies(handle),
        agent.session,
        range,
        agent,
        {
          owner: 'current-turn',
          stability: 'whole-surface',
          singleNodeState: false,
          allowDeferOnGuard: true,
          recoveryMode: currentRecovery || currentSeedRecovery,
          budgets: this.budgetsOf(spec),
        },
        signal,
      )
      if (passResult === null) {
        return result
      }
      result = passResult
      measurement = meter.measure(agent.session, header)
      if (measurement.totalTokens < spec.thresholdTokens) return result
    }

    throw new Error(
      `compaction still above threshold after ${spec.compactionRetries + 1} compaction attempts `
      + `(${measurement.totalTokens} estimated tokens >= threshold ${spec.thresholdTokens})`,
    )
  }

  /**
   * Compact one explicit inclusive surface range into a single state-class checkpoint.
   * @param start - inclusive first surface-node seq.
   * @param end - inclusive last surface-node seq.
   * @param agent - owner agent.
   * @param signal - optional cancellation signal.
   * @returns durable compaction result.
   */
  override async compactRegion(
    start: SessionSeq,
    end: SessionSeq,
    agent: Agent,
    signal?: AbortSignal,
  ): Promise<CompactionResult> {
    const handle = await this.recallProjection
    const state = handle.stateOf(agent.session)
    const range = validateSelectedRange(agent.session, state, start, end)
    const target = conversationTarget(agent, state.answeredRoute)
    const policy = target === undefined ? this.config : resolveTargetPolicy(this.config, target)
    const result = await runRecallableCompactionPass(
      this.passDependencies(handle),
      agent.session,
      range,
      agent,
      {
        owner: 'current-turn',
        stability: 'selected-span',
        singleNodeState: true,
        allowDeferOnGuard: false,
        recoveryMode: false,
        budgets: this.budgetsOf(policy),
      },
      signal,
    )
    /* v8 ignore next -- allowDeferOnGuard is false, so null is never returned here. */
    if (result === null) throw new Error('compactRegion unexpectedly deferred')
    return result
  }

  /**
   * Force one idle-session recallable compaction below pressure threshold and
   * flush after the bracket closes.
   * @param agent - idle agent whose maintenance slot is reserved.
   * @param signal - cancellation signal.
   * @param sourceCommandId - optional initiating command id.
   * @returns committed result, or `null` when no safe compactable range exists.
   */
  override compactNow(
    agent: Agent,
    signal: AbortSignal,
    sourceCommandId?: CommandId,
  ): Promise<CompactionResult | null> {
    signal.throwIfAborted()
    try {
      return agent.runMaintenance(async (agentSignal) => {
        const operationSignal = AbortSignal.any([agentSignal, signal])
        try {
          operationSignal.throwIfAborted()
          const handle = await this.recallProjection
          const state = handle.stateOf(agent.session)
          const recoveryMode = isRecoveryNeeded(agent.session, state)
          const range = selectRecallableRange(
            agent.session,
            this.ctx.tokenMeter.measure(agent.session),
            0,
            state,
          )
          if (range === null) return null
          const target = conversationTarget(agent, state.answeredRoute)
          const policy = target === undefined ? this.config : resolveTargetPolicy(this.config, target)
          return await runRecallableCompactionPass(
            this.passDependencies(handle),
            agent.session,
            range,
            agent,
            {
              owner: null,
              stability: 'selected-span',
              singleNodeState: false,
              allowDeferOnGuard: false,
              recoveryMode,
              budgets: this.budgetsOf(policy),
              ...sourceCommandId === undefined ? {} : { sourceCommandId },
              flush: async () => {
                await this.ctx.sessions.flush(agent.session)
              },
            },
            operationSignal,
          )
        } catch (error: unknown) {
          if (agentSignal.aborted && operationSignal.reason === agentSignal.reason) {
            throw new ManualCompactionError('cancelled', 'manual compaction was cancelled', { cause: error })
          }
          operationSignal.throwIfAborted()
          throw error
        }
      })
    } catch (error: unknown) {
      throw new ManualCompactionError(
        'busy',
        'manual compaction requires an idle agent with no waking queued work',
        { cause: error },
      )
    }
  }

  private budgetsOf(policy: Pick<
    RecallChunkBudgets,
    'chunkTokens' | 'stubTokens' | 'stateMaxTokens' | 'recentStubsContext'
  >): RecallChunkBudgets {
    return {
      chunkTokens: policy.chunkTokens,
      stubTokens: policy.stubTokens,
      stateMaxTokens: policy.stateMaxTokens,
      recentStubsContext: policy.recentStubsContext,
    }
  }

  private passDependencies(handle: ProjectionHandle<RecallableCompactionState>): PassDependencies {
    return {
      meter: this.ctx.tokenMeter,
      sessionQuery: this.ctx.sessionQuery,
      readState: session => handle.stateOf(session),
      summarizeStub: (input, owner, abort) => this.summarizeStub(input, owner, abort),
      summarizeState: (input, owner, abort) => this.summarizeState(input, owner, abort),
      recover: (error, agent, sourceEventSeqs, signal) => this.ctx.waterfall('compaction/summary-error', {
        session: agent.session,
        sourceEventSeqs,
        error,
        ...signal === undefined ? {} : { signal },
      }, () => false),
      warn: (message) => { this.ctx.logger.warn(message) },
    }
  }
}

export default RecallableCompactionEngine
