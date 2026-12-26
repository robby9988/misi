/** Right Sidebar retention settings shared by the Host and Client. */
import type { Volatile } from '@deepseek-ai/cordis'

/** Limits for mounted Sidebar Session views. */
export interface SidebarRetention {
  /** Milliseconds to keep hidden views. Zero releases them immediately. */
  readonly closedGraceMs: number
  /** Number of background Sessions allowed to keep initialized bodies. */
  readonly maxBackgroundSessions: number
}

/** The Client reads these settings once per plugin activation. */
export interface SidebarRightConfig {
  retention: Volatile<SidebarRetention>
}
