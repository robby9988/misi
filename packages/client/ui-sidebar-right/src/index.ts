/** Host validation for right Sidebar view retention. */
import type { Context } from '@deepseek-ai/cordis'
import { MAX_TIMER_DELAY_MS } from '@deepseek-ai/dsh-timeout'
import z from '@deepseek-ai/schemastery'
import { RETENTION_DEFAULTS } from './defaults.ts'
import type { SidebarRetention, SidebarRightConfig } from './types.ts'

/** View retention limits synced to the browser. */
export type Config = SidebarRightConfig

/** The browser applies the resolved limits when the plugin activates. */
export const Config: z<{ retention?: Partial<SidebarRetention> }, Config> = z.object({
  retention: z.object({
    closedGraceMs: z.natural().max(MAX_TIMER_DELAY_MS).default(RETENTION_DEFAULTS.closedGraceMs),
    maxBackgroundSessions: z.natural().max(Number.MAX_SAFE_INTEGER).default(RETENTION_DEFAULTS.maxBackgroundSessions),
  }).default({}).volatile(),
})

/**
 * Register the Client configuration with the Loader.
 * @param _ctx - Host context.
 * @param _config - validated limits consumed by the Client.
 */
export function apply(_ctx: Context, _config: Config): void {}
