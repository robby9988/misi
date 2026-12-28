/**
 * Workspace instruction loader for AGENTS.md-compatible files.
 *
 * Baseline instructions enter durable context before the first request; successful fs
 * tool touches project nested, changed, and removed instructions into the inbox.
 * Plugin lifecycle reads use the optional `ctx.fs` provider, so providerless products
 * mount it as a no-op.
 *
 * @module @deepseek-ai/dsh-agent-instructions
 */

import type {} from '@deepseek-ai/dsh-working-directory'
import type { Context } from '@deepseek-ai/cordis'
import { registerParticipation } from '@deepseek-ai/dsh-scope'
import { Config, resolveConfig } from './config.ts'
import { createInstructionInbox } from './input/inbox.ts'
import { createFileTouchTracker } from './output/file-touches.ts'
import { name } from './state.ts'

export { Config, name }
/** Services required by workspace instruction projection. */
export const inject = ['agents', 'workingDirectory']
export {
  discoverBaselineInstructionFiles,
  loadBaselineInstructions,
} from './files.ts'
export type {
  InstructionFile,
  LoadedInstructionFile,
} from './files.ts'
export { renderAgentInstructions } from './render.ts'
export type { RenderedAgentInstructions, TruncatedInstruction } from './render.ts'

/**
 * Connect committed tool paths to the workspace context of the next step.
 * @param ctx - plugin context owning listeners and pending refreshes.
 * @param config - workspace discovery and rendering settings.
 */
export function apply(ctx: Context, config: Config): void {
  const resolved = resolveConfig(config)
  const lifecycle = new AbortController()
  const inbox = createInstructionInbox(ctx, resolved, lifecycle.signal)
  const touches = createFileTouchTracker(ctx, inbox.queueProjection)
  ctx.effect(
    () => () => {
      lifecycle.abort(new Error('agent-instructions disposed'))
      touches.clear()
    },
    'agent-instructions.projectionLifecycle',
  )
  ctx.on('session/event', touches.onSessionEvent)
  ctx.on('agent/pre-step', inbox.preStep)
  ctx.on('tools/result', touches.onResult)
  registerParticipation(ctx, 'agent-instructions:context:workspace', 'agent')
  registerParticipation(ctx, 'agent-instructions:feedback:file-touch', 'tools')
}
