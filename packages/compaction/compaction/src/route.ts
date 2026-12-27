/** Route selection for sizing the next request and summarizing accepted history. */

import type { LlmCallConfig } from '@deepseek-ai/dsh-llm'
import type { EpochHeader, Session } from '@deepseek-ai/dsh-session'
import type { CompactionAgentContext } from './index.ts'

type Route = Pick<LlmCallConfig, 'provider' | 'model'>

/** Detach a route that names both provider and model; any other value is no route. */
function completeRoute(route: { provider?: string; model?: string } | undefined): Route | undefined {
  if (route?.provider === undefined || route.provider.length === 0
    || route.model === undefined || route.model.length === 0) return undefined
  return { provider: route.provider, model: route.model }
}

/**
 * The header a step on a newly selected route will request under, or undefined
 * when the selection keeps the latest durable route. The previous reasoning
 * effort never carries over; a previous output cap carries over only when the
 * caller set it, so the destination adapter materializes its own defaults.
 * @param previous - most recent durable request header.
 * @param selection - provider, model and optional effort captured for the step.
 * @returns the proposed header only when the route changes.
 */
export function switchedHeader(
  previous: EpochHeader | undefined,
  selection: Readonly<Pick<LlmCallConfig, 'provider' | 'model' | 'reasoningEffort'>>,
): EpochHeader | undefined {
  if (previous === undefined || completeRoute(previous.config) === undefined) return undefined
  if (previous.config.provider === selection.provider && previous.config.model === selection.model) return undefined
  const config: LlmCallConfig = { ...previous.config, ...selection }
  if (selection.reasoningEffort === undefined) delete config.reasoningEffort
  if (previous.adapterDefaults?.maxTokens === true) delete config.maxTokens
  const header: EpochHeader = { ...previous, config }
  delete header.adapterDefaults
  return header
}

/**
 * Read the exact provider and model of the last recorded request.
 * @param session - session whose request is being priced or retried.
 * @returns a detached route when both fields are present.
 */
export function routedTarget(session: Session): Route | undefined {
  return completeRoute(session.requestHeader()?.config)
}

/**
 * Reserve space for the completion when pricing the next request.
 * @param header - request being measured.
 * @param defaultMaxTokens - adapter default for the selected route.
 * @returns the explicit cap, the adapter default, or zero for an uncapped route.
 */
export function reservedCompletionTokens(header: EpochHeader, defaultMaxTokens: number | undefined): number {
  return header.config.maxTokens ?? defaultMaxTokens ?? 0
}

/**
 * Resolve the route that summarizes the conversation and selects its policy
 * override. The route that last answered already accepted this history; the
 * latest header may name a route whose only request overflowed.
 * @param agent - supplies the latest header and the live fallback options.
 * @param answered - route recorded on the latest assistant message; `null` before the first one.
 * @returns the first complete route among `answered`, the latest header, and the agent options.
 */
export function conversationTarget(agent: CompactionAgentContext, answered: Route | null): Route | undefined {
  return completeRoute(answered ?? undefined) ?? routedTarget(agent.session) ?? completeRoute(agent.options)
}
