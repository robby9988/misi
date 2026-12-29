/** Host registry-response probing for the plugin installation dialog. */

import type { Context } from '@deepseek-ai/cordis'
import z from '@deepseek-ai/schemastery'
import { MAX_TIMER_DELAY_MS } from '@deepseek-ai/dsh-timeout'
import type {} from '@deepseek-ai/dsh-api-remote-access'
import { Remote, RemoteError, TypertRemoteService } from '@deepseek-ai/dsh-typert-protocol'

declare module '@deepseek-ai/cordis' {
  interface Context {
    pluginRegistryProbe: PluginRegistryProbe
  }
}

/** Registry-probe deadline and process-local cache policy. */
export interface Config {
  /** Public HTTPS endpoints returning success for a healthy registry. */
  registryProbeEndpoints: string[]
  /** Maximum simultaneous requests in a shared probe. */
  registryProbeConcurrency: number
  /** Whether the dialog can compare the public npm registries. */
  registryProbeEnabled: boolean
  /** Deadline for the parallel HTTPS probes, including response cleanup. */
  registryProbeTimeoutMs: number
  /** Lifetime of a winning registry or unavailable result. */
  registryProbeCacheTtlMs: number
}

/** Compares public registry responses on the Host; the Client owns the initial selection. */
export default class PluginRegistryProbe extends TypertRemoteService {
  static inject = ['remoteAccess']
  static Config: z<Partial<Config>, Config> = z.object({
    registryProbeEndpoints: z.array(z.string().pattern(/^https:\/\/[a-zA-Z0-9.-]+(?::[0-9]+)?\/[^\s]*$/)).min(1)
      .default(['https://registry.npmjs.org/-/ping', 'https://registry.npmmirror.com/-/ping']),
    registryProbeConcurrency: z.natural().min(1).max(32).default(2),
    registryProbeEnabled: z.boolean().default(true),
    registryProbeTimeoutMs: z.natural().min(1).max(MAX_TIMER_DELAY_MS).default(1500),
    registryProbeCacheTtlMs: z.natural().default(300000),
  })

  private readonly lifetime = new AbortController()
  private pending: Promise<string | null> | undefined
  private cached: { registry: string | null; expiresAt: number } | undefined

  constructor(ctx: Context, private readonly config: Config) {
    super(ctx, 'pluginRegistryProbe')
    for (const endpoint of config.registryProbeEndpoints) new URL(endpoint)
    ctx.effect(() => async () => {
      this.lifetime.abort()
      await this.pending
    })
  }

  /**
   * Race npm and npmmirror HTTPS ping responses through the Host's fetch proxy.
   * Concurrent readers share a probe; a winner cancels and awaits the other request.
   * @returns the first registry with a successful response, or null when disabled or neither responds successfully; results are cached.
   * @throws rejects when the service has been unloaded.
   */
  @Remote
  async fastest(): Promise<string | null> {
    this.lifetime.signal.throwIfAborted()
    if (!this.ctx.remoteAccess.allows({ kind: 'global' })) {
      throw new RemoteError('remote-access/denied', 'Registry probe denied', {
        action: 'pluginRegistryProbe/fastest', reason: 'no-allow',
      })
    }
    if (!this.config.registryProbeEnabled) return null
    if (this.cached !== undefined && this.cached.expiresAt > Date.now()) return this.cached.registry
    this.pending ??= this.probe().finally(() => { this.pending = undefined })
    return this.pending
  }

  private async probe(): Promise<string | null> {
    const finished = new AbortController()
    const signal = AbortSignal.any([this.lifetime.signal, finished.signal, AbortSignal.timeout(this.config.registryProbeTimeoutMs)])
    const endpoints = this.config.registryProbeEndpoints.values()
    const cleanup: Promise<void>[] = []
    const worker = async (): Promise<string> => {
      for (const endpoint of endpoints) {
        signal.throwIfAborted()
        let response: Response
        try {
          response = await fetch(endpoint, { signal, redirect: 'error' })
        } catch (error) {
          if (signal.aborted) throw error
          continue
        }
        if (response.body) cleanup.push(response.body.cancel().catch(() => undefined))
        if (response.ok) return new URL('/', endpoint).href
      }
      throw new Error('No registry responded successfully')
    }
    const count = Math.min(this.config.registryProbeConcurrency, this.config.registryProbeEndpoints.length)
    const requests = Array.from({ length: count }, worker)
    let registry: string | null
    try {
      registry = await Promise.any(requests)
    } catch (_unavailableRegistries) {
      registry = null
    } finally {
      finished.abort()
      await Promise.allSettled(requests)
      await Promise.all(cleanup)
    }
    if (!this.lifetime.signal.aborted) this.cached = { registry, expiresAt: Date.now() + this.config.registryProbeCacheTtlMs }
    return registry
  }
}
