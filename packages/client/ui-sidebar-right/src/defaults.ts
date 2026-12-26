/** Retention limits shared by the Host schema and Clients awaiting their first synced value. */
import type { SidebarRetention } from './types.ts'

/** Limits for an entry without retention overrides. */
export const RETENTION_DEFAULTS: SidebarRetention = Object.freeze({
  closedGraceMs: 3 * 60_000,
  maxBackgroundSessions: 3,
})
