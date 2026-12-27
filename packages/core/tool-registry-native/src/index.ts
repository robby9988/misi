/** Native root registry and optional per-Agent declaration loading. @module */
import type { Context } from '@deepseek-ai/cordis'
import z from '@deepseek-ai/schemastery'
import { NativeToolRegistry } from '@deepseek-ai/dsh-tools/pipeline'
import { OnDemandRegistry } from './on-demand.ts'

export { NativeToolRegistry }

/** Cordis plugin name. */
export const name = 'native-tool-registry'
/** Tool registration and scoped dispatch. */
export const inject = ['tools']

/** Native tool declaration settings. */
export interface Config {
  /** Offer a loader for tools with an on-demand or automatic loading policy. */
  onDemand?: boolean
}

/** Eager declarations are the default for existing compositions. */
export const Config: z<Config> = z.object({ onDemand: z.boolean().default(false) })

/**
 * Install a native root in the mounting scope.
 * The root keeps the registrations it received after unloading, so accepted batches settle their calls.
 * @param ctx - context owning the root selection and its lifetime.
 * @param config - opt in to selective tool declarations for this scope.
 */
export function apply(ctx: Context, config: Config = {}): void {
  ctx.tools.setRoot(config.onDemand ? new OnDemandRegistry(ctx) : new NativeToolRegistry())
}
