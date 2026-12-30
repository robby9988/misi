/** Idle release and bounded residency of ordinary Web Agents with a resumable Session log. */

import type { Context } from '@deepseek-ai/cordis'
import { agentCarrier, type Agent } from '@deepseek-ai/dsh-agent'
import { errorChain } from '@deepseek-ai/dsh-llm'
import type { SessionId } from '@deepseek-ai/dsh-session'
import type { ApiSessionAgentController } from './agent.ts'

interface ResidencyPolicy {
  readonly idleReleaseMs: number
  readonly residencySweepMs: number
  readonly maxResidentSessions: number
}

/** A Web Agent's foreground activity ends when its running turn returns to idle. */
export class ApiSessionResidency {
  /** Insertion order tracks LRU recency (oldest first, most recently touched/tracked last). */
  private readonly lastForegroundAt = new Map<Agent, number>()
  private foregroundAgent: Agent | undefined
  private policy: ResidencyPolicy | undefined
  private timer: NodeJS.Timeout | undefined
  private pending: Promise<void> | undefined
  private evictionRequested = false

  /**
   * @param ctx - Host context owning the sweep and its activity checks.
   * @param agents - owner of Web Agent handles.
   */
  constructor(private readonly ctx: Context, private readonly agents: ApiSessionAgentController) {}

  /**
   * Enable non-overlapping idle sweeps and optional resident-count eviction
   * while at least one resumable Agent is tracked.
   * @param idleReleaseMs - minimum elapsed foreground inactivity, or zero to disable time-based release.
   * @param residencySweepMs - interval between checks in milliseconds.
   * @param maxResidentSessions - maximum tracked resident sessions before evicting
   *   the least-recently-used eligible idle session, or zero to disable the cap.
   */
  start(idleReleaseMs: number, residencySweepMs: number, maxResidentSessions = 0): void {
    if (idleReleaseMs === 0 && maxResidentSessions === 0) return
    this.ctx.effect(() => {
      this.policy = { idleReleaseMs, residencySweepMs, maxResidentSessions }
      return async () => {
        this.policy = undefined
        this.evictionRequested = false
        this.disarmTimer()
        this.lastForegroundAt.clear()
        this.foregroundAgent = undefined
        await this.pending
      }
    }, 'session-controller.residency')
  }

  /**
   * Start the idle clock for a resumable Session and enforce the resident cap if exceeded.
   * @param agent - newly created, forked or resumed Web Agent.
   */
  track(agent: Agent): void {
    // A memory-only Agent or a header without a working directory cannot be resumed.
    if (this.ctx.get('sessionPersistence') !== undefined && agent.session.header.cwd !== undefined
      && agent.session.header.origin !== 'subagent') {
      this.lastForegroundAt.delete(agent)
      this.lastForegroundAt.set(agent, Date.now())
      this.foregroundAgent = agent
      this.armTimer()
      if (this.policy !== undefined
        && this.policy.maxResidentSessions > 0
        && this.lastForegroundAt.size > this.policy.maxResidentSessions) {
        this.scheduleEviction()
      }
    }
  }

  /**
   * End idle tracking for one generation.
   * @param agent - exact Agent leaving the live registry.
   */
  forget(agent: Agent): void {
    this.lastForegroundAt.delete(agent)
    if (this.foregroundAgent === agent) this.foregroundAgent = undefined
    if (this.lastForegroundAt.size === 0) this.disarmTimer()
  }

  private armTimer(): void {
    if (this.policy === undefined || this.policy.idleReleaseMs === 0 || this.timer !== undefined) return
    const { residencySweepMs } = this.policy
    this.timer = setInterval(() => {
      this.runPending(true)
    }, residencySweepMs)
    this.timer.unref()
  }

  private disarmTimer(): void {
    if (this.timer === undefined) return
    clearInterval(this.timer)
    this.timer = undefined
  }

  /**
   * Refresh foreground activity and LRU position without opening a cold Session.
   * @param sessionId - existing Agent to refresh.
   */
  touch(sessionId: SessionId): void {
    const agent = this.ctx.agents.get(sessionId)
    if (agent !== undefined && this.lastForegroundAt.has(agent)) {
      this.lastForegroundAt.delete(agent)
      this.lastForegroundAt.set(agent, Date.now())
      this.foregroundAgent = agent
    }
  }

  private scheduleEviction(): void {
    this.evictionRequested = true
    this.runPending(false)
  }

  private runPending(includeIdleSweep: boolean): void {
    if (this.pending !== undefined) return
    const policy = this.policy
    /* v8 ignore next -- callers check policy before scheduling; guards timer race */
    if (policy === undefined) return
    this.pending = this.drainWork(policy, includeIdleSweep).finally(() => {
      this.pending = undefined
    })
  }

  private hasQueuedEviction(): boolean {
    return this.evictionRequested
  }

  private async drainWork(policy: ResidencyPolicy, includeIdleSweep: boolean): Promise<void> {
    if (includeIdleSweep) {
      await this.sweepIdle(policy.idleReleaseMs)
    }
    if (policy.maxResidentSessions > 0) {
      while (this.policy !== undefined && this.lastForegroundAt.size > policy.maxResidentSessions) {
        this.evictionRequested = false
        const evictedAny = await this.evictExcess(policy.maxResidentSessions)
        if (!evictedAny && !this.hasQueuedEviction()) break
      }
    }
  }

  private eligibleToRelease(agent: Agent): boolean {
    return this.lastForegroundAt.has(agent)
      && this.ctx.agents.get(agent.id) === agent && agent.status === 'idle'
      && agent.inbox.nextTurn.length === 0 && agent.inbox.nextStep.length === 0
      && this.ctx.bail(agentCarrier(agent), 'agent/retain-idle', { agent }) !== true
      && !this.ctx.typertGateway.getPendingRemoteEvents().some(event => String(event.agentId) === agent.id)
  }

  private idle(agent: Agent, idleReleaseMs: number): boolean {
    const last = this.lastForegroundAt.get(agent)
    return last !== undefined && Date.now() - last >= idleReleaseMs && this.eligibleToRelease(agent)
  }

  private evictableForCap(agent: Agent): boolean {
    return agent !== this.foregroundAgent && this.eligibleToRelease(agent)
  }

  private async inactive(sessionId: SessionId): Promise<boolean> {
    const activity = await this.ctx.waterfall('workspace/session-activity', { sessionId }, () => Promise.resolve([]))
    return activity.length === 0
  }

  private async releaseIfEligible(agent: Agent, stillEligible: () => boolean): Promise<boolean> {
    if (!stillEligible() || !await this.inactive(agent.id) || !stillEligible()) return false
    const cut = agent.session.seq
    if (!await this.ctx.sessions.flush(agent.session)) return false
    // Activity can resume during either await. Recheck the exact flushed cut before synchronous disposal starts.
    if (await this.inactive(agent.id) && stillEligible() && agent.session.seq === cut) {
      await this.agents.release(agent.id, agent)
      return !this.lastForegroundAt.has(agent)
    }
    return false
  }

  private async sweepIdle(idleReleaseMs: number): Promise<void> {
    for (const agent of [...this.lastForegroundAt.keys()]) {
      try {
        await this.releaseIfEligible(agent, () => this.idle(agent, idleReleaseMs))
      } catch (error) {
        this.ctx.logger.warn(`session-controller: idle release of "${agent.id}" failed: ${errorChain(error)}`)
      }
    }
  }

  private async evictExcess(maxResidentSessions: number): Promise<boolean> {
    let evictedAny = false
    for (const agent of [...this.lastForegroundAt.keys()]) {
      if (this.policy === undefined || this.lastForegroundAt.size <= maxResidentSessions) break
      try {
        const evicted = await this.releaseIfEligible(
          agent,
          () => this.policy !== undefined
            && this.lastForegroundAt.size > maxResidentSessions
            && this.evictableForCap(agent),
        )
        if (evicted) evictedAny = true
      } catch (error) {
        this.ctx.logger.warn(`session-controller: resident-cap release of "${agent.id}" failed: ${errorChain(error)}`)
      }
    }
    return evictedAny
  }
}
