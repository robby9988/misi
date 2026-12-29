/** Read-only discovery of plugin effects through their normal Cordis event filters. @module */
import { Context } from '@deepseek-ai/cordis'
import { scopeTarget, type Scoped } from './index.ts'
import { beginRegistration, type ContributionRegistration } from './registration.ts'

/** One installed contribution, independent of whether a particular input triggers it. */
export interface Participation {
  readonly definitionId: `${string}:${'context' | 'policy' | 'feedback' | 'driver'}:${string}`
  readonly surface: 'agent' | 'tools'
  readonly registration: ContributionRegistration
}

declare module '@deepseek-ai/cordis' {
  interface Events {
    /**
     * Enumerate installed effects visible to the same subject as their primary listener.
     * @param surface - event family being observed.
     * @param collect - synchronous receiver for one visible installation.
     * @mode emit
     */
    'contribution/inspect'(this: Scoped<object>, surface: Participation['surface'], collect: (row: Participation) => void): void
  }
}

/**
 * Publish a plugin's participation for the lifetime of its listeners.
 * @param ctx - context owning those listeners.
 * @param definitionId - package-qualified contribution.
 * @param surface - subject used to filter the primary event.
 * @returns disposer for this observation.
 */
export function registerParticipation(ctx: Context, definitionId: Participation['definitionId'], surface: Participation['surface']): () => void | Promise<void> {
  return ctx.effect(function* () {
    const { registration, release } = beginRegistration(ctx, ctx[Context.root])
    yield release
    const remove = ctx.on('contribution/inspect', (query, collect) => {
      if (query === surface) collect({ definitionId, surface, registration })
    })
    yield () => { remove() }
  }, definitionId)
}

/**
 * Read visible effects using the Agent and tools service as their respective event subjects.
 * @param ctx - observing host.
 * @param agent - Agent and scope key.
 * @param tools - selected tools service, retaining its isolation filter.
 * @returns one row per visible contribution installation.
 */
export function inspectParticipations(ctx: Context, agent: object, tools: object): Participation[] {
  const rows: Participation[] = []
  const collect = (row: Participation): void => { rows.push(row) }
  ctx.emit(scopeTarget(agent, agent), 'contribution/inspect', 'agent', collect)
  ctx.emit(scopeTarget(tools, agent), 'contribution/inspect', 'tools', collect)
  return rows
}
