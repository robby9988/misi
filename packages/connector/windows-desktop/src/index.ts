/** Opt-in Windows Office, clipboard, CIM query, and notification connector. */
import type {} from '@deepseek-ai/dsh-subprocess'
import type {} from '@deepseek-ai/dsh-tools'
import type { Context } from '@deepseek-ai/cordis'
import type { Agent } from '@deepseek-ai/dsh-agent'
import { desktopConfig, resolveDesktopConfig } from './config.ts'
import { WindowsDesktopError } from './error.ts'
import { registerDesktopTools } from './tools.ts'
import { registerNotifications } from './notifications.ts'
import { DesktopWorker } from './worker-client.ts'
import type { DesktopConfig, DesktopCapabilities, DesktopInvoke } from './types.ts'

/** Loader name for the optional Windows desktop connector. */
export const name = 'windows-desktop'
/** Services used for managed processes and model-facing tool registration. */
export const inject = ['tools', 'subprocess']

declare module '@deepseek-ai/cordis' {
  interface Context {
    /** Optional Desktop Host native Office COM registration probe bypassing PowerShell startup. */
    windowsOfficeCapabilities?: (signal: AbortSignal) => Promise<DesktopCapabilities | undefined>
  }
}

interface SharedCapabilityEntry {
  promise: Promise<DesktopCapabilities>
  refs: number
}

const sharedCapabilityProbes = new WeakMap<object, Map<string, SharedCapabilityEntry>>()

async function probeCapabilitiesViaWorker(
  ctx: Context,
  resolved: DesktopConfig,
  signal: AbortSignal,
): Promise<DesktopCapabilities> {
  const probe = new DesktopWorker(ctx.subprocess, resolved)
  ctx.effect(() => () => probe.dispose())
  try {
    const value = await probe.request('capabilities', {}, signal)
    if (typeof value.excel !== 'boolean' || typeof value.word !== 'boolean' || typeof value.outlook !== 'boolean') {
      throw new WindowsDesktopError('Invalid Office capability response.', 'WINDOWS_DESKTOP_PROTOCOL_ERROR')
    }
    return { excel: value.excel, word: value.word, outlook: value.outlook }
  } finally {
    await probe.dispose()
  }
}

async function resolveCapabilities(
  ctx: Context,
  resolved: DesktopConfig,
  signal: AbortSignal,
): Promise<DesktopCapabilities> {
  const nativeProbe = ctx.get('windowsOfficeCapabilities')
  if (nativeProbe !== undefined) {
    try {
      const value = await nativeProbe(signal)
      if (value !== undefined
        && typeof value.excel === 'boolean'
        && typeof value.word === 'boolean'
        && typeof value.outlook === 'boolean') {
        return { excel: value.excel, word: value.word, outlook: value.outlook }
      }
    } catch {
      signal.throwIfAborted()
    }
  }
  const subprocessKey = ctx.subprocess as object
  const cacheKey = resolved.executable
  let byExec = sharedCapabilityProbes.get(subprocessKey)
  if (byExec === undefined) {
    byExec = new Map()
    sharedCapabilityProbes.set(subprocessKey, byExec)
  }
  let entry = byExec.get(cacheKey)
  if (entry === undefined) {
    const created: SharedCapabilityEntry = {
      promise: probeCapabilitiesViaWorker(ctx, resolved, signal),
      refs: 0,
    }
    void created.promise.catch(() => {
      if (byExec?.get(cacheKey) === created) byExec.delete(cacheKey)
    })
    byExec.set(cacheKey, created)
    entry = created
  }
  entry.refs++
  const held = entry
  ctx.effect(() => () => {
    held.refs--
    if (held.refs <= 0 && byExec?.get(cacheKey) === held) {
      byExec.delete(cacheKey)
    }
  })
  return await held.promise
}
/** Settings validated before acquiring desktop access. */
export interface Config extends DesktopConfig {}
/** Loader settings schema; desktop writes are disabled by default. */
export const Config = desktopConfig

/**
 * Register installed Office, clipboard, CIM query, and notification capabilities on Windows.
 * @param ctx - plugin context with local subprocess and tools services.
 * @param config - PowerShell path, operation budgets, notification settings, and explicit mutation opt-in.
 */
export async function apply(ctx: Context, config: Config): Promise<void> {
  const resolved = resolveDesktopConfig(config)
  const lifecycle = new AbortController()
  const stop = (): void => { lifecycle.abort(new WindowsDesktopError('Windows desktop plugin unloaded.', 'WINDOWS_DESKTOP_DISPOSED')) }
  ctx.effect(() => stop)
  ctx.on('internal/plugin', (fiber) => {
    if (fiber === ctx.fiber && fiber.uid === null) stop()
  })
  const environment = await ctx.subprocess.terminalEnvironment(lifecycle.signal)
  if (environment.platform !== 'windows') return
  if (resolved.notifications.enabled && !ctx.subprocess.supportsHostNodeWorkers) {
    throw new WindowsDesktopError('Native desktop notifications require host-local Node workers.', 'WINDOWS_DESKTOP_UNAVAILABLE')
  }

  const capabilities = await resolveCapabilities(ctx, resolved, lifecycle.signal)
  lifecycle.signal.throwIfAborted()

  await registerNotifications(ctx, resolved, lifecycle.signal)

  const workers = new Map<Agent, DesktopWorker>()
  ctx.effect(() => async () => {
    const owned = [...workers.values()]
    workers.clear()
    const results = await Promise.allSettled(owned.map(worker => worker.dispose()))
    const errors: unknown[] = []
    for (const result of results) {
      if (result.status === 'rejected') errors.push(result.reason)
    }
    if (errors.length > 0) throw new AggregateError(errors, 'Windows desktop workers did not all exit')
  })
  const invoke: DesktopInvoke = (operation, args, signal, owner) => {
    lifecycle.signal.throwIfAborted()
    let worker = workers.get(owner)
    if (worker === undefined) {
      worker = new DesktopWorker(ctx.subprocess, resolved, 'office')
      const owned = worker
      workers.set(owner, owned)
      owner.ctx.effect(() => async () => {
        try {
          await owned.dispose()
        } finally {
          if (workers.get(owner) === owned) workers.delete(owner)
        }
      })
    }
    return worker.request(operation, args, signal)
  }
  registerDesktopTools(ctx, resolved, capabilities, invoke, lifecycle.signal)
}
