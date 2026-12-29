/** Execution mode and resource limits for the Node PTC provider. */
import z from '@deepseek-ai/schemastery'
import type { MemoryTier } from '@deepseek-ai/dsh-memory-profile'
import { MAX_TIMER_DELAY_MS } from '@deepseek-ai/dsh-timeout'
import type { LaunchConfig } from './launch.ts'
import { resolvePersistentExecution } from './configuration.ts'
import { resolvePtcHardwareLimits, type PtcHardwareLimits } from './worker-budget.ts'

/** Deployment-varying runtime bounds and launch choices. */
export interface Config {
  /** Worker invocation in the subprocess world; omitted selects the local carrier. */
  launch?: LaunchConfig
  /** persistent-in-memory, the default, retains a REPL per owner; per-call uses fresh async function bodies; vm-script uses VM contexts. */
  executionMode?: 'per-call' | 'persistent-in-memory' | 'vm-script'
  /** Retain a Script process and context per stateOwner; only supported with executionMode: vm-script. */
  scriptPersistence?: boolean
  /**
   * Run persistent-in-memory programs as scoped REPL statements whose later calls receive copies of earlier top-level bindings;
   * omitted, it is `SCOPED_REPL_BY_DEFAULT` from configuration.ts, currently true, with persistent-in-memory and false otherwise.
   */
  replScoped?: boolean
  /**
   * Restrict the program-visible API surface in VM-backed modes (`scoped-repl`, `repl`, `vm-script`) by
   * exposing only ECMAScript built-ins, standard timers, `console`, `inspect`, `Image`, and host bindings,
   * rejecting `import`/`import()` (unless satisfied by a runner `ProgramImportHandler`), and disabling
   * string/Wasm code generation in `scoped-repl` and `vm-script`. This is not a security isolation boundary
   * (host functions share the process, and OS file/process access is enforced by `sandbox`).
   * Unsupported with `executionMode: per-call` (rejects at load).
   */
  disableNodeApi?: boolean
  /** Default elapsed deadline, including nested tool and approval waits. */
  timeoutMs?: number
  /** Maximum numeric elapsed budget accepted by resolve. */
  maxTimeoutMs?: number
  /** Combined serialized output and completion or diagnostic cap; terminal data takes priority over captured output. */
  maxOutputBytes?: number
  /** V8 old-generation heap limit in MiB; native allocations are excluded. */
  maxOldGenerationSizeMb?: number
  /** Maximum control message, outstanding binding-argument and queued control-output bytes. */
  maxMessageBytes?: number
  /** Maximum simultaneous host binding calls accepted from a program. */
  maxPendingCalls?: number
  /** Time to wait for cooperative stop acknowledgment before terminating the process. */
  stopGraceMs?: number
  /** Managed process termination and output-drain grace in milliseconds. */
  graceMs?: number
  /** Optional hardware memory tier override (`low`, `balanced`, `high`); defaults to `DSH_MEMORY_TIER` or host RAM. */
  memoryTier?: MemoryTier
  /** Starting worker-count tier before repeated pressure scales up; clamped to the hardware ceiling. */
  initialMaxWorkers?: number
  /** Upper worker-count limit; always clamped to the hardware ceiling derived from host RAM and CPU parallelism. */
  maxWorkers?: number
  /** Cap-pressure attempts within `escalationWindowMs` before stepping the worker cap up by one tier. */
  escalationThreshold?: number
  /** Sliding window in milliseconds for dynamic worker-cap escalation. */
  escalationWindowMs?: number
  /** Base-tier idle timeout in milliseconds before reclaiming an unused persistent worker (`0` disables). */
  idleTimeoutMs?: number
  /** Faster idle timeout in milliseconds when live workers exceed the base tier. */
  elevatedIdleTimeoutMs?: number
}

/** Configuration after Loader defaults, hardware ceilings, and executable selection. */
export type ResolvedConfig = Omit<Required<Config>, 'memoryTier' | 'initialMaxWorkers' | 'maxWorkers'> & {
  readonly memoryTier?: MemoryTier
  readonly initialMaxWorkers: number
  readonly maxWorkers: number
  readonly hardwareLimits: PtcHardwareLimits
}
/** Loader defaults for the Node PTC provider. */
export const NodeConfig: z<Config> = z.object({
  executionMode: z.union([z.const('per-call'), z.const('persistent-in-memory'), z.const('vm-script')]).default('persistent-in-memory'),
  scriptPersistence: z.boolean().default(false),
  replScoped: z.boolean(),
  disableNodeApi: z.boolean().default(false),
  timeoutMs: z.number().default(120_000),
  maxTimeoutMs: z.number().default(600_000),
  maxOutputBytes: z.number().default(67_108_864),
  maxOldGenerationSizeMb: z.number(),
  maxMessageBytes: z.number().default(134_217_728),
  maxPendingCalls: z.number().default(128),
  stopGraceMs: z.number().default(3_000),
  graceMs: z.number().default(3_000),
  memoryTier: z.union([z.const('low'), z.const('balanced'), z.const('high')]),
  initialMaxWorkers: z.number(),
  maxWorkers: z.number(),
  escalationThreshold: z.number().default(3),
  escalationWindowMs: z.number().default(60_000),
  idleTimeoutMs: z.number().default(300_000),
  elevatedIdleTimeoutMs: z.number().default(60_000),
  launch: z.union([
    z.object({ kind: z.const('node-script').required(), executable: z.string().required(), bootstrapPath: z.string() }),
    z.object({ kind: z.const('embedded').required(), executable: z.string().required() }),
  ]),
})

/**
 * Select the scoped REPL setting for the configured execution mode.
 * @param config - Loader-defaulted fields whose `replScoped` may be omitted.
 * @returns The explicit setting; when omitted, the setting that `resolvePersistentExecution` writes for function bodies with
 * `persistent-in-memory`, and false in other modes.
 */
export function resolveReplScoped(config: Pick<Config, 'executionMode' | 'replScoped'>): boolean {
  return config.replScoped ?? (config.executionMode === 'persistent-in-memory' && resolvePersistentExecution().replScoped)
}

/**
 * Resolve hardware-derived defaults for heap and worker-pool limits.
 * @param config - Loader-defaulted configuration with optional overrides.
 * @returns Hardware limits paired with effective heap and worker-tier bounds.
 */
export function resolveWorkerBounds(config: Pick<Config, 'memoryTier' | 'initialMaxWorkers' | 'maxWorkers' | 'maxOldGenerationSizeMb'>): {
  readonly hardwareLimits: PtcHardwareLimits
  readonly initialMaxWorkers: number
  readonly maxWorkers: number
  readonly maxOldGenerationSizeMb: number
} {
  for (const key of ['initialMaxWorkers', 'maxWorkers'] as const) {
    const value = config[key]
    if (value !== undefined && (!Number.isSafeInteger(value) || value <= 0)) {
      throw new Error(`ptc-runtime-node: ${key} must be a positive integer`)
    }
  }
  const hardwareLimits = resolvePtcHardwareLimits(config)
  return {
    hardwareLimits,
    initialMaxWorkers: hardwareLimits.baseMaxWorkers,
    maxWorkers: hardwareLimits.hardMaxWorkers,
    maxOldGenerationSizeMb: config.maxOldGenerationSizeMb ?? hardwareLimits.defaultWorkerHeapMb,
  }
}

/**
 * Validate resolved Node limits and paths.
 * @param config - Loader-defaulted fields with the selected executable.
 */
export function validateConfig(config: ResolvedConfig): void {
  if (config.scriptPersistence && config.executionMode !== 'vm-script') throw new Error('ptc-runtime-node: scriptPersistence requires executionMode: vm-script')
  if (config.replScoped && config.executionMode !== 'persistent-in-memory') throw new Error('ptc-runtime-node: replScoped requires executionMode: persistent-in-memory')
  if (config.disableNodeApi && config.executionMode === 'per-call') throw new Error('ptc-runtime-node: disableNodeApi is not supported with executionMode: per-call')
  for (const [key, value] of Object.entries(config)) {
    if (typeof value !== 'number') continue
    if (key === 'idleTimeoutMs') {
      if (!Number.isFinite(value) || value < 0) throw new Error(`ptc-runtime-node: ${key} must be non-negative and finite`)
      continue
    }
    if (!Number.isFinite(value) || value <= 0) throw new Error(`ptc-runtime-node: ${key} must be positive and finite`)
  }
  for (const key of ['timeoutMs', 'maxTimeoutMs', 'graceMs', 'stopGraceMs', 'escalationWindowMs', 'idleTimeoutMs', 'elevatedIdleTimeoutMs'] as const) {
    if (config[key] > MAX_TIMER_DELAY_MS) throw new Error(`ptc-runtime-node: ${key} exceeds the supported timer range`)
  }
  if (!Number.isSafeInteger(config.maxOutputBytes) || config.maxOutputBytes < 4) throw new Error('ptc-runtime-node: maxOutputBytes must be an integer of at least 4')
  if (!Number.isSafeInteger(config.maxMessageBytes)) throw new Error('ptc-runtime-node: maxMessageBytes must be an integer')
  if (!Number.isSafeInteger(config.maxPendingCalls)) throw new Error('ptc-runtime-node: maxPendingCalls must be an integer')
  if (!Number.isSafeInteger(config.maxOldGenerationSizeMb)) throw new Error('ptc-runtime-node: maxOldGenerationSizeMb must be an integer')
  if (!Number.isSafeInteger(config.escalationThreshold)) throw new Error('ptc-runtime-node: escalationThreshold must be an integer')
  if (!Number.isSafeInteger(config.escalationWindowMs)) throw new Error('ptc-runtime-node: escalationWindowMs must be an integer')
  if (!Number.isSafeInteger(config.idleTimeoutMs)) throw new Error('ptc-runtime-node: idleTimeoutMs must be an integer')
  if (!Number.isSafeInteger(config.elevatedIdleTimeoutMs)) throw new Error('ptc-runtime-node: elevatedIdleTimeoutMs must be an integer')
}
