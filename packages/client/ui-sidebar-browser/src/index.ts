/** Host companion for the Sidebar Browser Client plugin. */
import type { Context } from '@deepseek-ai/cordis'
import z from '@deepseek-ai/schemastery'
import { WEBVIEW_DEFAULTS } from './defaults.ts'
import type { SidebarBrowserConfig, WebviewLimits } from './types.ts'

/** Desktop guest budget synced to the browser. */
export type Config = SidebarBrowserConfig

/** The browser applies the resolved limit when the plugin activates. */
export const Config: z<{ webview?: Partial<WebviewLimits> }, Config> = z.object({
  webview: z.object({
    maxLive: z.natural().min(1).max(64).default(WEBVIEW_DEFAULTS.maxLive),
  }).default({}).volatile(),
})

/**
 * Register the Client configuration with the Loader.
 * @param _ctx - Host context.
 * @param _config - validated limit consumed by the Client.
 */
export function apply(_ctx: Context, _config: Config): void {}
