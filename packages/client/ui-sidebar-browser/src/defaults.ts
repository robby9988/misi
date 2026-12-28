/** Guest limits shared by the Host schema and Clients awaiting their first synced value. */
import type { WebviewLimits } from './types.ts'

/** Limits for an entry without webview overrides. */
export const WEBVIEW_DEFAULTS: WebviewLimits = Object.freeze({ maxLive: 2 })
