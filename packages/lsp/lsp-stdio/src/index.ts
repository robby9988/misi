/**
 * Generic stdio language-server backend for `ctx.lsp`. One plugin instance configures a named table
 * of server commands and registers one isolated provider for each entry. Every provider lazily
 * single-flights one server process per canonical workspace target, serves transient-open queries
 * through it, and replaces a selected transport that fails before or during the next read-only
 * query. Providers read sources through `ctx.fs` and launch servers through
 * `ctx.subprocess`, so both local and remote implementations share one host.
 *
 * Namespace plugin (named exports, no default export). Lifecycle is effect-scoped: disposal
 * unregisters from `ctx.lsp` and tears down every live server.
 * @module @deepseek-ai/dsh-lsp-stdio
 */

import type { Context } from '@deepseek-ai/cordis'
import z from '@deepseek-ai/schemastery'
import { LspError, type LspProviderId } from '@deepseek-ai/dsh-lsp'
import { HarnessError } from '@deepseek-ai/dsh-error'
import type {
  LspProvider,
  LspProviderQuery,
  LspQueryResult,
} from '@deepseek-ai/dsh-lsp'
import { MAX_TIMER_DELAY_MS } from '@deepseek-ai/dsh-timeout'
import { resolveHostRuntimeMemoryBudgets } from '@deepseek-ai/dsh-memory-profile'
import { abortable, abortError } from './abort.ts'
import { canonicalizeWorkspace, readHostSource } from './host.ts'
import type { HostWorkspace } from './host.ts'
import { LspInstance } from './instance.ts'
import type { ConnectionSpawner } from './connection.ts'
import type { InstanceSpec } from './instance.ts'
import { brandString } from '@deepseek-ai/dsh-brand'

/** Cordis plugin name for loader diagnostics. */
export const name = 'lsp-stdio'

/** Services required by this plugin. */
export const inject = ['fs', 'lsp', 'subprocess']

const DEFAULT_MAX_MESSAGE_BYTES = 16_000_000
const DEFAULT_MAX_STDERR_BYTES = 1_000_000
const DEFAULT_MAX_DOCUMENT_BYTES = 4_000_000
const DEFAULT_SHUTDOWN_TIMEOUT_MS = 5_000
const DEFAULT_KILL_GRACE_MS = 2_000
const DEFAULT_IDLE_TIMEOUT_MS = 600_000

/** One configured local language server and its host bounds. */
export interface LspLocalServerConfig {
  /** Executable to spawn (absolute, or resolved on PATH at load). */
  command: string
  /** Lowercase leading-dot extension → LSP language id (e.g. `{ '.ts': 'typescript' }`). */
  extensionToLanguage: Record<string, string>
  /** Arguments passed to the executable (no shell). Default `[]`. */
  args?: string[]
  /** Extra env vars merged on top of the scrubbed ambient env. Default `{}`. */
  env?: Record<string, string>
  /** Static `initialize` options forwarded to the server. Default `null`. */
  initializationOptions?: unknown
  /** Static answer to every `workspace/configuration` item. Default `null`. */
  configuration?: unknown
  /** Largest single framed message accepted from the server (bytes). Default 16000000. */
  maxMessageBytes?: number
  /** Largest stderr tail retained for diagnostics (bytes). Default 1000000. */
  maxStderrBytes?: number
  /** Largest source file this host will open (bytes). Default 4000000. */
  maxDocumentBytes?: number
  /** Graceful `shutdown`/`exit` budget before escalation (ms). Default 5000. */
  shutdownTimeoutMs?: number
  /** Request-cancel and SIGTERM→SIGKILL grace (ms). Default 2000. */
  killGraceMs?: number
  /**
   * Maximum pooled instances across workspaces for this provider; `0` means unlimited.
   * Omission defaults from the host memory profile (`1 / 2 / 4`).
   */
  maxInstances?: number
  /** Milliseconds an idle language server stays alive before graceful shutdown; `0` disables idle shutdown. Default 600000. */
  idleTimeoutMs?: number
}

/** Plugin configuration: provider id → local language-server configuration. */
export interface Config {
  /** Non-empty table of stable provider ids to independent local server configurations. */
  servers: Record<string, LspLocalServerConfig>
}

/** One server config after schemastery fills every default. */
type ResolvedServerConfig = Required<LspLocalServerConfig>
type WorkspaceKey = HostWorkspace['target']['targetKey']

const LspLocalServerConfig: z<LspLocalServerConfig> = z.object({
  command: z.string().required(),
  args: z.array(String).default([]),
  env: z.dict(String).default({}),
  extensionToLanguage: z.dict(String).required(),
  initializationOptions: z.any().default(null),
  configuration: z.any().default(null),
  maxMessageBytes: z.number().default(DEFAULT_MAX_MESSAGE_BYTES),
  maxStderrBytes: z.number().default(DEFAULT_MAX_STDERR_BYTES),
  maxDocumentBytes: z.number().default(DEFAULT_MAX_DOCUMENT_BYTES),
  shutdownTimeoutMs: z.number().max(MAX_TIMER_DELAY_MS).default(DEFAULT_SHUTDOWN_TIMEOUT_MS),
  killGraceMs: z.number().max(MAX_TIMER_DELAY_MS).default(DEFAULT_KILL_GRACE_MS),
  maxInstances: z.number(),
  idleTimeoutMs: z.number().max(MAX_TIMER_DELAY_MS).default(DEFAULT_IDLE_TIMEOUT_MS),
})

export const Config: z<Config> = z.object({
  servers: z.dict(LspLocalServerConfig).required(),
})

/** Propagate teardown failures only after every sibling has settled. */
function throwTeardownFailures(results: readonly PromiseSettledResult<void>[], message: string): void {
  const failures: unknown[] = []
  for (const result of results) {
    if (result.status === 'rejected') failures.push(result.reason)
  }
  if (failures.length === 1) throw failures[0]
  if (failures.length > 1) throw new AggregateError(failures, message)
}

/**
 * A coded query failure whose instance teardown also failed. It keeps the query failure's `name`
 * and `code` so tool results route on the query outcome; `cause` aggregates both failures. It does
 * not keep the query failure's class, so route on `name` and `code`, not `instanceof`.
 */
class LspQueryTeardownError extends HarnessError {
  constructor(query: HarnessError, teardown: unknown, cause: AggregateError) {
    super(`${query.message}; language server teardown also failed: ${messageOf(teardown)}`, query.code, { cause })
    this.name = query.name
  }
}

/**
 * Combine a query failure with the teardown failure of its instance. A `HarnessError` query
 * failure keeps its identity on the combined error; any other query failure has no identity to keep
 * and both surface as an `AggregateError`.
 */
function queryAndTeardownFailure(query: unknown, teardown: unknown): Error {
  const both = new AggregateError([query, teardown], 'LSP operation and teardown failed')
  return query instanceof HarnessError ? new LspQueryTeardownError(query, teardown, both) : both
}

/** Read a thrown value's message for a combined failure report. */
function messageOf(error: unknown): string {
  return error instanceof Error ? error.message : String(error)
}

/**
 * Register the configured stdio LSP providers. Resolves every executable at load (after credential
 * scrubbing) before publishing any provider; each process launches lazily on its first matching
 * query.
 * @param ctx - the plugin context carrying `fs`, `lsp`, and `subprocess`.
 * @param config - the resolved plugin configuration (schemastery has filled every default).
 */
export async function apply(ctx: Context, config: Config): Promise<void> {
  const entries = Object.entries(config.servers)
  if (entries.length === 0) throw new Error('lsp-stdio: servers must contain at least one server')

  const setupAbort = new AbortController()
  const stopSetupCancellation = ctx.on('internal/plugin', (fiber) => {
    // An async plugin callback must observe its own disposal before Cordis can
    // run effect cleanup, because unload otherwise waits for this callback.
    if (fiber === ctx.fiber && fiber.uid === null) {
      setupAbort.abort(new Error('lsp-stdio setup disposed'))
    }
  })

  const defaultMaxInstances = resolveHostRuntimeMemoryBudgets().lspMaxInstances
  // Resolve every server-local setting before registration so a bad later command or bound cannot
  // publish an earlier provider. Registry-level mapping conflicts are rolled back below.
  const providers = await (async () => {
    const lookups = entries.map(async ([providerId, rawConfig]) => {
      if (providerId.trim() === '') throw new Error('lsp-stdio: server ids must be non-empty strings')
      const resolved = {
        ...rawConfig,
        maxInstances: rawConfig.maxInstances ?? defaultMaxInstances,
      } as ResolvedServerConfig
      validateServerConfig(providerId, resolved)
      const executable = await ctx.subprocess.resolveExecutable(
        resolved.command,
        resolved.env,
        setupAbort.signal,
      )
      setupAbort.signal.throwIfAborted()
      return new LocalLspProvider(
        providerId,
        ctx.fs,
        resolved,
        executable,
        spec => ctx.subprocess.spawn(spec),
        (error) => { ctx.logger.warn(`lsp-stdio(${providerId}): background server teardown failed: ${messageOf(error)}`) },
      )
    })
    try {
      return await Promise.all(lookups)
    } catch (error: unknown) {
      setupAbort.abort(error)
      await Promise.allSettled(lookups)
      throw error
    } finally {
      stopSetupCancellation()
    }
  })()

  ctx.effect(() => {
    const disposers: Array<() => void> = []
    try {
      for (const provider of providers) disposers.push(ctx.lsp.registerProvider(provider))
    } catch (error) {
      for (const dispose of disposers.reverse()) dispose()
      throw error
    }
    return async () => {
      // Remove every route before process teardown so no new query can enter a draining provider.
      for (const dispose of disposers.reverse()) dispose()
      const results = await Promise.allSettled(providers.map(provider => provider.disposeAll()))
      throwTeardownFailures(results, 'lsp-stdio provider teardown failed')
    }
  }, 'lsp-stdio.registerProviders')
}

/** Validate one resolved server entry before any provider in the table is registered. */
function validateServerConfig(providerId: string, resolved: ResolvedServerConfig): void {
  // Teardown budgets feed `deadline()`, whose `<= 0` is the internal no-timeout sentinel; a
  // nonpositive value would let a server that ignores shutdown hang disposal forever. Fail at load.
  assertTimer(providerId, 'shutdownTimeoutMs', resolved.shutdownTimeoutMs)
  assertTimer(providerId, 'killGraceMs', resolved.killGraceMs)
  assertOptionalTimer(providerId, 'idleTimeoutMs', resolved.idleTimeoutMs)
  // Byte caps must be positive: a nonpositive stderr cap defeats the retained-tail bound
  // (`slice(-0)` keeps everything), `maxMessageBytes: 0` makes every response fatal, and a bad
  // document cap fails later in the read path instead of at load.
  assertPositiveInteger(providerId, 'maxStderrBytes', resolved.maxStderrBytes)
  assertPositiveInteger(providerId, 'maxMessageBytes', resolved.maxMessageBytes)
  assertPositiveInteger(providerId, 'maxDocumentBytes', resolved.maxDocumentBytes)
  assertNonNegativeInteger(providerId, 'maxInstances', resolved.maxInstances)
}

/** Reject a timer value Node would clamp instead of scheduling as configured. */
function assertTimer(providerId: string, name: string, value: number): void {
  if (!Number.isInteger(value) || value < 1 || value > MAX_TIMER_DELAY_MS) {
    throw new Error(`lsp-stdio: servers.${providerId}.${name} must be a positive integer no greater than ${MAX_TIMER_DELAY_MS}`)
  }
}

/** Reject an optional timer value (`0` disables) outside Node's safe timer range. */
function assertOptionalTimer(providerId: string, name: string, value: number): void {
  if (!Number.isInteger(value) || value < 0 || value > MAX_TIMER_DELAY_MS) {
    throw new Error(`lsp-stdio: servers.${providerId}.${name} must be a non-negative integer no greater than ${MAX_TIMER_DELAY_MS}`)
  }
}

/** Reject a nonpositive or non-integer config value at load, so misconfiguration fails loud. */
function assertPositiveInteger(providerId: string, name: string, value: number): void {
  if (!Number.isInteger(value) || value < 1) {
    throw new Error(`lsp-stdio: servers.${providerId}.${name} must be a positive integer`)
  }
}

/** Reject a negative or non-integer count at load (`0` disables the bound). */
function assertNonNegativeInteger(providerId: string, name: string, value: number): void {
  if (!Number.isSafeInteger(value) || value < 0) {
    throw new Error(`lsp-stdio: servers.${providerId}.${name} must be a non-negative integer`)
  }
}

/** Per-instance pool bookkeeping for LRU eviction and idle shutdown. */
interface PoolMeta {
  readonly workspaceKey: WorkspaceKey
  inFlight: number
  lastUsedAt: number
  idleTimer: NodeJS.Timeout | undefined
}

/** A pooled generic provider: one server process per canonical workspace, created on demand. */
class LocalLspProvider implements LspProvider {
  readonly id: LspProviderId
  readonly extensionToLanguage: Readonly<Record<string, string>>
  /** One live instance per stable canonical workspace identity, ordered from LRU to MRU. */
  private readonly instances = new Map<WorkspaceKey, LspInstance>()
  /** Pool activity and idle-timer bookkeeping keyed by live instance. */
  private readonly poolMeta = new Map<LspInstance, PoolMeta>()
  /** Background idle/LRU instance disposals awaited by `disposeAll()`. */
  private readonly evictions = new Set<Promise<void>>()
  /** One complete source-read→open→query→close serialization tail per canonical workspace. */
  private readonly queues = new Map<WorkspaceKey, Promise<void>>()
  /** Workspace canonicalizations that have not entered a provider-owned queue yet. */
  private readonly workspaceLookups = new Set<Promise<void>>()
  private readonly lifetime = new AbortController()
  private disposed = false

  constructor(
    providerId: string,
    private readonly fs: Context['fs'],
    private readonly config: ResolvedServerConfig,
    private readonly executable: string,
    private readonly spawner: ConnectionSpawner,
    private readonly onBackgroundError?: (error: unknown) => void,
  ) {
    this.id = brandString<LspProviderId>(providerId)
    this.extensionToLanguage = config.extensionToLanguage
  }

  /** Read the disposed flag through a method so a `query()` await cannot narrow it to a literal. */
  private isDisposed(): boolean {
    return this.disposed
  }

  /** Reject work that cannot publish or use a provider-owned instance. */
  private assertActive(signal?: AbortSignal): void {
    /* v8 ignore next -- the seam unregisters this provider before disposal; direct in-flight calls
       exercise the post-await check instead. */
    if (this.isDisposed()) throw new LspError('lsp-stdio provider is disposed', 'LSP_DISPOSED')
    if (signal?.aborted) throw abortError(signal)
  }

  /** Fuse caller cancellation with provider disposal for every filesystem and protocol await. */
  private querySignal(signal?: AbortSignal): AbortSignal {
    return signal === undefined
      ? this.lifetime.signal
      : AbortSignal.any([signal, this.lifetime.signal])
  }

  async query(request: LspProviderQuery, signal?: AbortSignal): Promise<LspQueryResult> {
    // Honor an already-aborted signal before provider I/O so a canceled request never starts a server.
    this.assertActive(signal)
    const querySignal = this.querySignal(signal)
    const workspaceResult = canonicalizeWorkspace(this.fs, request.workspaceRoot, querySignal)
    const workspaceLookup = workspaceResult.then(() => undefined, () => undefined)
    this.workspaceLookups.add(workspaceLookup)
    let workspace: HostWorkspace
    try {
      workspace = await workspaceResult
    } finally {
      this.workspaceLookups.delete(workspaceLookup)
    }
    this.assertActive(querySignal)
    const workspaceKey = workspace.target.targetKey
    return this.enqueue(workspaceKey, querySignal, async () => {
      this.assertActive(querySignal)
      // Read inside the workspace queue but before spawning: a queued query sees current bytes when
      // its turn starts, while an invalid source still cannot leave an idle process pooled.
      const source = await readHostSource(this.fs, request.filePath, workspace, this.config.maxDocumentBytes, querySignal)
      // Disposal may have snapshotted the instance map while host I/O was pending. Re-check before a
      // synchronous get-or-create so every spawned process remains owned by teardown.
      this.assertActive(querySignal)
      if (!this.instances.has(workspaceKey)) await this.ensureCapacity(querySignal)
      let instance = this.instanceFor(workspaceKey, workspace)
      let canRetryTransport = true
      for (;;) {
        const meta = this.acquireUse(workspaceKey, instance)
        const [queryOutcome] = await Promise.allSettled([
          instance.query(request, source, querySignal),
        ])
        this.releaseUse(meta)
        let teardownOutcome: PromiseSettledResult<void> | undefined
        if (instance.dead) {
          ;[teardownOutcome] = await Promise.allSettled([instance.dispose()])
          // A dead instance is never reusable, even when its final quiescence observation fails.
          this.evictIfCurrent(workspaceKey, instance)
        } else if (meta.inFlight === 0 && this.instances.get(workspaceKey) === instance) {
          this.trimOverflow()
          this.armIdleTimer(instance, meta)
        }
        if (teardownOutcome?.status === 'rejected') {
          if (queryOutcome.status === 'rejected') {
            throw queryAndTeardownFailure(queryOutcome.reason, teardownOutcome.reason)
          }
          throw teardownOutcome.reason
        }
        if (queryOutcome.status === 'fulfilled') return queryOutcome.value
        // A selected child can have died while idle or fail during the next write. Queries are
        // read-only, so replace that transport once and retry transparently after clean disposal.
        if (!canRetryTransport || !instance.isTransportFailure(queryOutcome.reason)) {
          throw queryOutcome.reason
        }
        canRetryTransport = false
        this.assertActive(querySignal)
        if (!this.instances.has(workspaceKey)) await this.ensureCapacity(querySignal)
        instance = this.instanceFor(workspaceKey, workspace)
      }
    })
  }

  /** Serialize one complete query lifecycle for a canonical workspace. */
  private enqueue<T>(workspace: WorkspaceKey, signal: AbortSignal | undefined, run: () => Promise<T>): Promise<T> {
    const previous = this.queues.get(workspace) ?? Promise.resolve()
    const result = abortable(previous, signal).then(run)
    // The tail follows the actual prior work even when this caller aborts its wait. It never rejects,
    // so later callers serialize without inheriting an earlier query's outcome.
    const tail = previous.then(() => result).then(() => undefined, () => undefined)
    this.queues.set(workspace, tail)
    void tail.then(() => {
      if (this.queues.get(workspace) === tail) this.queues.delete(workspace)
    })
    return result
  }

  /** Return or synchronously publish the one instance for a canonical workspace. */
  private instanceFor(workspaceKey: WorkspaceKey, workspace: HostWorkspace): LspInstance {
    this.assertActive()
    const existing = this.instances.get(workspaceKey)
    if (existing !== undefined) return existing
    const created = this.createInstance(workspace)
    this.instances.set(workspaceKey, created)
    this.poolMeta.set(created, { workspaceKey, inFlight: 0, lastUsedAt: Date.now(), idleTimer: undefined })
    return created
  }

  /** Mark one instance active, clear its idle timer, and refresh its MRU order. */
  private acquireUse(workspaceKey: WorkspaceKey, instance: LspInstance): PoolMeta {
    let meta = this.poolMeta.get(instance)
    /* v8 ignore next 4 -- instanceFor always publishes PoolMeta alongside the instance. */
    if (meta === undefined) {
      meta = { workspaceKey, inFlight: 0, lastUsedAt: Date.now(), idleTimer: undefined }
      this.poolMeta.set(instance, meta)
    }
    this.clearIdleTimer(meta)
    meta.inFlight++
    meta.lastUsedAt = Date.now()
    if (this.instances.get(workspaceKey) === instance) {
      this.instances.delete(workspaceKey)
      this.instances.set(workspaceKey, instance)
    }
    return meta
  }

  /** Record completion of one query on an instance. */
  private releaseUse(meta: PoolMeta): void {
    meta.inFlight--
    meta.lastUsedAt = Date.now()
  }

  /** Evict the least-recently-used idle instances until a slot is free, or stop when all slots are busy. */
  private async ensureCapacity(signal: AbortSignal): Promise<void> {
    if (this.config.maxInstances === 0) return
    while (this.instances.size >= this.config.maxInstances) {
      const victim = this.findLruIdleVictim()
      if (victim === undefined) return
      const eviction = this.detachAndDispose(victim[0], victim[1])
      await abortable(eviction, signal)
      this.assertActive(signal)
    }
  }

  /** Reclaim excess idle instances after a temporary concurrent burst finishes. */
  private trimOverflow(): void {
    if (this.config.maxInstances === 0) return
    while (this.instances.size > this.config.maxInstances) {
      const victim = this.findLruIdleVictim()
      if (victim === undefined) return
      void this.detachAndDispose(victim[0], victim[1])
    }
  }

  /** Pick the least-recently-used pooled instance with no in-flight queries. */
  private findLruIdleVictim(): [WorkspaceKey, LspInstance] | undefined {
    for (const [key, instance] of this.instances) {
      const meta = this.poolMeta.get(instance)
      if (meta === undefined || meta.inFlight === 0) return [key, instance]
    }
    return undefined
  }

  /** Remove one idle instance from the pool and gracefully shut it down in the background. */
  private detachAndDispose(workspaceKey: WorkspaceKey, instance: LspInstance): Promise<void> {
    const meta = this.poolMeta.get(instance)
    if (meta !== undefined) this.clearIdleTimer(meta)
    if (this.instances.get(workspaceKey) === instance) this.instances.delete(workspaceKey)
    this.poolMeta.delete(instance)
    const eviction = instance.dispose().catch((error: unknown) => {
      this.onBackgroundError?.(error)
    })
    this.evictions.add(eviction)
    void eviction.finally(() => { this.evictions.delete(eviction) })
    return eviction
  }

  /** Arm an unref'd idle timer when an instance finishes all in-flight queries. */
  private armIdleTimer(instance: LspInstance, meta: PoolMeta): void {
    if (this.config.idleTimeoutMs === 0 || this.disposed || meta.inFlight > 0 || instance.dead
      || this.instances.get(meta.workspaceKey) !== instance) {
      return
    }
    this.clearIdleTimer(meta)
    const timer = setTimeout(() => {
      if (meta.idleTimer !== timer) return
      meta.idleTimer = undefined
      if (this.disposed || meta.inFlight > 0 || this.instances.get(meta.workspaceKey) !== instance) return
      void this.detachAndDispose(meta.workspaceKey, instance)
    }, this.config.idleTimeoutMs)
    timer.unref()
    meta.idleTimer = timer
  }

  /** Cancel a pending idle timer on an instance. */
  private clearIdleTimer(meta: PoolMeta): void {
    if (meta.idleTimer === undefined) return
    clearTimeout(meta.idleTimer)
    meta.idleTimer = undefined
  }

  /** Drop the slot iff it still contains this instance. */
  private evictIfCurrent(workspace: WorkspaceKey, instance: LspInstance): void {
    const meta = this.poolMeta.get(instance)
    if (meta !== undefined) this.clearIdleTimer(meta)
    this.poolMeta.delete(instance)
    /* v8 ignore next -- mismatch requires another query to replace the slot before this finally runs. */
    if (this.instances.get(workspace) === instance) this.instances.delete(workspace)
  }

  private createInstance(workspace: HostWorkspace): LspInstance {
    const spec: InstanceSpec = {
      command: this.executable,
      args: this.config.args,
      cwd: workspace.canonicalPath,
      workspaceUri: workspace.fileUrl,
      env: this.config.env,
      configuration: this.config.configuration,
      initializationOptions: this.config.initializationOptions,
      maxMessageBytes: this.config.maxMessageBytes,
      maxStderrBytes: this.config.maxStderrBytes,
      shutdownTimeoutMs: this.config.shutdownTimeoutMs,
      killGraceMs: this.config.killGraceMs,
    }
    return new LspInstance(spec, this.spawner)
  }

  /** Dispose every live instance and block further queries. */
  async disposeAll(): Promise<void> {
    this.disposed = true
    this.lifetime.abort(new LspError('lsp-stdio provider is disposed', 'LSP_DISPOSED'))
    for (const meta of this.poolMeta.values()) this.clearIdleTimer(meta)
    const live = [...this.instances.values()]
    const evictions = [...this.evictions]
    const draining = [...this.queues.values()]
    const resolving = [...this.workspaceLookups]
    this.instances.clear()
    this.poolMeta.clear()
    const results = await Promise.allSettled([
      ...live.map(instance => instance.dispose()),
      ...evictions,
      ...draining,
      ...resolving,
    ])
    this.queues.clear()
    this.workspaceLookups.clear()
    throwTeardownFailures(results, 'lsp-stdio instance teardown failed')
  }
}
