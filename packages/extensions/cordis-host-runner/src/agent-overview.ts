/** Read-only summary of one Agent's step and scoped services. @module */
import type { Agent } from '@deepseek-ai/dsh-agent'
import type {} from '@deepseek-ai/dsh-agent-preset-registry'
import type {} from '@deepseek-ai/dsh-goal'
import type {} from '@deepseek-ai/dsh-jobs'
import type {} from '@deepseek-ai/dsh-subagent'
import type {} from '@deepseek-ai/dsh-token-meter'
import type { ToolDefinition } from '@deepseek-ai/dsh-tools'
import type { JsonValue } from '@deepseek-ai/dsh-util-values'
import { loaderNames } from './tool-search.ts'

function treeCapacity(agent: Agent) {
  const service = agent.ctx.get('subagents')
  if (!service) return null
  try {
    const { running, limit } = service.capacityOf(agent)
    return { occupied: running, limit }
  } catch (error) {
    // A detached child can lose its tree root while still finishing a tool call.
    if (error instanceof Error && error.name === 'SubagentError' && 'code' in error && error.code === 'UNAUTHORIZED') return null
    throw error
  }
}

/**
 * Summarize scoped activity without messages, job labels, goal text or configuration values.
 * @param agent - Live querying Agent.
 * @param direct - Remaining direct step declarations, absent for standalone queries.
 * @returns Compact counts and availability. Null indicates missing evidence.
 */
export function agentOverview(agent: Agent, direct: readonly ToolDefinition[] | undefined): JsonValue {
  const { session, ctx, inbox } = agent
  const header = session.requestHeader()?.config
  const next = agent.model.current()
  const pressure = ctx.get('tokenMeter')?.contextPressure(session)
  const names = new Set(direct?.map(tool => tool.name))
  const loader = direct?.find(tool => tool.name === 'load_tools')
  const catalog = loaderNames(direct)
  const pending = catalog?.filter(name => !names.has(name))
  const delegation = direct?.find(tool => tool.name === 'subagent')
    ?? (pending?.includes('subagent') ? ctx.tools.get('subagent', agent) : undefined)
  const fields = delegation?.parameters.properties
  const latest = session.toolHistory().updates.at(-1)
  const additions = latest?.additions.map(tool => tool.name).filter(name => names.has(name)) ?? []
  const goals = ctx.get('goals')
  const goal = goals?.get(agent)
  const jobs = ctx.get('jobs')?.list(agent.id).filter(job => job.owner === agent.id)
  return {
    preset: ctx.get('agentPresets')?.presetForSession(session) ?? session.header.agentPreset ?? null,
    status: agent.status,
    lastRequest: header ? { provider: header.provider, model: header.model } : null,
    nextSelection: next ? { provider: next.provider, model: next.model } : null,
    tools: {
      basis: direct ? 'step' : 'unknown',
      direct: direct?.length ?? null,
      loadTools: direct ? !!loader : null,
      catalog: catalog?.length ?? null,
      pending: pending?.length ?? null,
      activeCatalogTools: catalog?.filter(name => names.has(name)) ?? null,
      lastRecordedAdditions: direct && latest ? additions : null,
    },
    subagent: {
      entry: !direct ? null : names.has('subagent') ? 'direct' : pending?.includes('subagent') ? 'loadable' : 'unavailable',
      selectModel: fields ? Object.hasOwn(fields, 'model') : null,
      selectPreset: fields ? Object.hasOwn(fields, 'agent_preset') : null,
      treeSlots: treeCapacity(agent),
    },
    context: {
      lastReportedInputTokens: pressure?.pressureTokens ?? null,
      windowTokens: session.requestContext()?.contextWindow ?? null,
      nextStepMessages: inbox.nextStep.length,
      nextTurnMessages: inbox.nextTurn.length,
    },
    goal: goal ? { phase: goal.phase, activation: goal.activation, roundsStarted: goal.roundsStarted, maxRounds: goal.maxGoalRounds }
      : goals ? { phase: 'none' } : null,
    ownedJobs: jobs ? {
      running: jobs.filter(job => job.status === 'running').length,
      stopping: jobs.filter(job => job.status === 'stopping').length,
    } : null,
  }
}
