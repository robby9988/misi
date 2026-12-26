/** Hardware-derived V8 heap and Chromium disk-cache limits for Desktop processes. */

import {
  parseMemoryTier,
  readHostMemoryInput,
  resolveMemoryProfile,
  type HostMemoryInput,
  type MemoryProfile,
  type MemoryTier,
} from '@deepseek-ai/dsh-memory-profile'

/** Command-line surface used before `app.whenReady()` to configure Chromium renderer switches. */
export interface DesktopCommandLine {
  getSwitchValue(switchName: string): string
  appendSwitch(switchName: string, value?: string): void
}

/**
 * Resolve Desktop process memory ceilings from host measurements and the optional `DSH_MEMORY_TIER`
 * environment override. Invalid override values log a warning and fall back to host detection so
 * startup does not fail before crash recovery is installed.
 * @param env - Process environment to read `DSH_MEMORY_TIER` from.
 * @param host - Host memory and parallelism measurements; defaults to the live machine.
 * @param warn - Warning sink for invalid override values.
 * @returns Effective memory ceilings for Desktop renderer and Host processes.
 */
export function resolveDesktopMemoryProfile(
  env: NodeJS.ProcessEnv = process.env,
  host: HostMemoryInput = readHostMemoryInput(),
  warn: (message: string) => void = console.warn,
): MemoryProfile {
  let tierOverride: MemoryTier | undefined
  const configured = env.DSH_MEMORY_TIER
  try {
    tierOverride = parseMemoryTier(configured)
  } catch (_invalidTier) {
    warn(`dsh desktop: ignoring invalid DSH_MEMORY_TIER=${JSON.stringify(configured)}; expected low, balanced, or high`)
  }
  return resolveMemoryProfile({ ...host, tierOverride })
}

/**
 * Apply renderer V8 heap and Chromium disk-cache switches before `app.whenReady()`.
 * `app.commandLine.appendSwitch('js-flags', ...)` bounds Chromium renderer and webview processes;
 * the Electron main process only honors `--js-flags` passed at process startup.
 * @param commandLine - Electron `app.commandLine` instance.
 * @param profile - Resolved memory ceilings for the current launch.
 */
export function applyDesktopChromiumMemorySwitches(
  commandLine: DesktopCommandLine,
  profile: Pick<MemoryProfile, 'rendererHeapMb' | 'diskCacheBytes'>,
): void {
  const existingJsFlags = commandLine.getSwitchValue('js-flags').trim()
  const heapFlag = `--max-old-space-size=${String(profile.rendererHeapMb)}`
  commandLine.appendSwitch('js-flags', existingJsFlags === '' ? heapFlag : `${existingJsFlags} ${heapFlag}`)
  if (profile.diskCacheBytes !== undefined) {
    commandLine.appendSwitch('disk-cache-size', String(profile.diskCacheBytes))
  }
}
