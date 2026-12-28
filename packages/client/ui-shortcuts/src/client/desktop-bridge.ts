/** Structural reader for the optional Desktop multimodal preload bridge. */

/** Persisted Desktop global shortcut and push-to-talk preferences. */
export interface DesktopMultimodalPreferences {
  readonly voiceToggleAccelerator: string
  readonly snapAccelerator: string
  readonly win32PttEnabled: boolean
  readonly win32PttKey: 'right_alt' | 'right_ctrl'
}

/** Shortcut registration state reported by the Desktop shell. */
export type DesktopShortcutState = 'registered' | 'conflict' | 'disabled' | 'unsupported'

/** Push-to-talk activation state reported by the Desktop shell. */
export type DesktopPttState = 'active' | 'inactive' | 'disabled' | 'unavailable'

/** Live Desktop shortcut and push-to-talk readiness snapshot. */
export interface DesktopMultimodalStatus {
  readonly preferences: DesktopMultimodalPreferences
  readonly voiceShortcut: DesktopShortcutState
  readonly snapShortcut: DesktopShortcutState
  readonly win32Ptt: DesktopPttState
  /** Whether the renderer currently reports a subscribed voice-input consumer. */
  readonly voiceConsumerActive: boolean
}

/** Desktop multimodal methods used by the host settings UI. */
export interface DesktopMultimodalSettingsApi {
  getStatus(): Promise<DesktopMultimodalStatus>
  updatePreferences(patch: Partial<DesktopMultimodalPreferences>): Promise<DesktopMultimodalStatus>
}

interface WindowWithDshDesktop {
  readonly dshDesktop?: { readonly multimodal?: DesktopMultimodalSettingsApi }
}

/**
 * Read the optional Desktop multimodal bridge without importing `apps/desktop`.
 * @returns the preload bridge when running inside Desktop, or undefined on Web.
 */
export function getDesktopMultimodalSettings(): DesktopMultimodalSettingsApi | undefined {
  if (typeof window === 'undefined') return undefined
  return (window as WindowWithDshDesktop).dshDesktop?.multimodal
}
