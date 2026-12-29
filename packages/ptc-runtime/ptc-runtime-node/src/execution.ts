/** Select program syntax and own temporary or retained Node processes. */
import { stripTypeScriptTypes } from 'node:module'
import { isAbsolute } from 'node:path'
import type { Context } from '@deepseek-ai/cordis'
import { PtcRuntimeError, type PtcProgramFormat, type PtcRunRequest, type PtcRunResult, type PtcRunSpec } from '@deepseek-ai/dsh-ptc-runtime'
import { assertNever } from '@deepseek-ai/dsh-util-values'
import { clampTimeout } from '@deepseek-ai/dsh-timeout'
import type { ResolvedConfig } from './config.ts'
import { validateBindings } from './bindings.ts'
import { OutputLedger } from './output-ledger.ts'
import type { PolicyProcesses } from './policy-processes.ts'
import { ProgramWorker } from './worker.ts'
import { quietRuntimeCall } from './environment.ts'
import { PtcWorkerTierController } from './worker-budget.ts'
import type { SandboxExecutionPolicy } from '@deepseek-ai/dsh-sandbox'

/** Syntax, state retention and model guidance selected during provider construction. */
export interface ExecutionMode {
  /** Child evaluator selected independently of process lifetime. */
  readonly format: PtcProgramFormat
  /** Whether caller-owned objects retain processes between runs. */
  readonly retainsState: boolean
  /** Model-facing syntax, output and recovery rules. */
  readonly executionInstructions: string
  /**
   * Erase TypeScript in the selected syntax without executing the program.
   * @param program - Model-written TypeScript source.
   * @returns JavaScript accepted by the selected evaluator.
   */
  stripTypes(program: string): string
}

/**
 * Select program semantics and create their shared process owner.
 * @param ctx - Provider lifecycle and execution services.
 * @param config - Validated configuration with loader defaults.
 * @param processes - Policy invalidation and process cleanup coordination.
 * @returns Mode selection and temporary or retained execution through one process implementation.
 */
export function createExecution(ctx: Context, config: ResolvedConfig, processes: PolicyProcesses): NodeExecution {
  return new NodeExecution(ctx, config, processes, resolveMode(config))
}

interface WorkerRecord {
  owner: object | undefined
  lastUsedAt: number
  idleTimer: ReturnType<typeof setTimeout> | undefined
  idleEviction?: Promise<void>
  standby: boolean
  readonly initialization: string | undefined
}

function sameSandboxPolicy(left: SandboxExecutionPolicy, right: SandboxExecutionPolicy): boolean {
  if (left.mode !== right.mode || left.workspaceRoot !== right.workspaceRoot || left.sessionId !== right.sessionId) {
    return false
  }
  const leftRoots = left.additionalWritableRoots ?? []
  const rightRoots = right.additionalWritableRoots ?? []
  return leftRoots.length === rightRoots.length && leftRoots.every((root, index) => root === rightRoots[index])
}

/** Temporary processes and optional object-owned reuse share one process implementation. */
class NodeExecution {
  private readonly owners = new WeakMap<object, ProgramWorker>()
  private readonly workers = new Map<ProgramWorker, WorkerRecord>()
  private readonly pool: PtcWorkerTierController
  private standby: ProgramWorker | undefined

  /**
   * Own process instances and optional owner lookup for one provider.
   * @param ctx - Provider lifecycle and execution services.
   * @param config - Validated limits and selected executable.
   * @param processes - Provider-owned policy invalidation and cleanup.
   * @param mode - Program syntax and TypeScript erasure.
   */
  constructor(
    private readonly ctx: Context, private readonly config: ResolvedConfig,
    private readonly processes: PolicyProcesses, readonly mode: ExecutionMode,
  ) {
    this.pool = new PtcWorkerTierController(
      config.initialMaxWorkers,
      config.maxWorkers,
      config.escalationThreshold,
      config.escalationWindowMs,
    )
  }

  /** Active dynamic worker-cap tier for diagnostics and testing. */
  get currentWorkerCap(): number { return this.pool.currentCap }

  /** Stop every owned process, retaining failed cleanup for a later retry. */
  async dispose(): Promise<void> {
    this.standby = undefined
    const entries = [...this.workers.entries()]
    for (const [, record] of entries) this.clearIdleTimer(record)
    const results = await Promise.allSettled(entries.map(async ([worker]) => {
      await worker.dispose()
      this.removeWorker(worker)
    }))
    const failed = results.find(result => result.status === 'rejected')
    if (failed?.status === 'rejected') throw failed.reason
  }

  /**
   * Pre-warm one standby worker within the active tier cap so the next matching call skips cold boot.
   * @param policy - Sandbox policy that the standby worker will serve.
   * @param cwd - Absolute working directory for the standby process.
   * @param initialization - Type-erased setup source, if registered.
   */
  async preload(policy: SandboxExecutionPolicy, cwd: string, initialization: string | undefined): Promise<void> {
    if (!isAbsolute(cwd)) throw new PtcRuntimeError('ptc-runtime-node: preload requires an absolute cwd', 'PTC_RUNTIME_INVALID_ARGUMENT')
    if (this.standby !== undefined && !this.standby.closed) return
    if (this.workers.size >= this.pool.currentCap) return
    const worker = this.createWorker(policy, this.mode.retainsState, initialization, undefined, true)
    this.standby = worker
    await worker.warmup(cwd)
    // A run can claim the starting process and take ownership of its idle timer.
    if (this.standby !== worker) return
    if (worker.closed) {
      await worker.dispose()
      this.removeWorker(worker)
      return
    }
    this.armIdleTimer(worker)
  }

  /**
   * Resolve the common file policy, directory and deadline defaults.
   * @param request - Program, bindings, owner, directory and elapsed budget.
   * @returns Resolved inputs with the selected file policy.
   */
  resolve(request: PtcRunRequest): PtcRunSpec {
    const sandboxPolicy = request.sandboxPolicy ?? this.ctx.sandboxPolicy.resolve()
    const cwd = request.cwd ?? sandboxPolicy.workspaceRoot
    if (!isAbsolute(cwd)) throw new PtcRuntimeError(`${this.mode.retainsState ? 'persistent PTC' : 'ptc-runtime-node'}: cwd must be absolute`, 'PTC_RUNTIME_INVALID_ARGUMENT')
    return { ...request, sandboxPolicy, cwd, timeoutMs: request.timeoutMs === null ? null : clampTimeout(request.timeoutMs, this.config.timeoutMs, this.config.maxTimeoutMs, this.mode.retainsState ? 'persistent PTC timeoutMs' : 'ptc-runtime-node: timeoutMs') }
  }

  /**
   * Evaluate in a temporary process or reuse an enabled state owner's process.
   * A call during idle eviction waits for cleanup. Failed cleanup still requires explicit release.
   * @param spec - Resolved request; concurrent calls for one owner are rejected.
   * @param initialization - Type-erased source for new environments, or undefined when none is registered.
   * @returns Captured logs, JSON completion, or a structured execution failure.
   */
  async run(spec: PtcRunSpec, initialization: string | undefined): Promise<PtcRunResult> {
    if (spec.sandboxPolicy === undefined) throw new PtcRuntimeError('ptc-runtime-node: run requires a resolved sandbox policy', 'PTC_RUNTIME_INVALID_ARGUMENT')
    if (!isAbsolute(spec.cwd) || (spec.timeoutMs !== null && (!Number.isFinite(spec.timeoutMs) || spec.timeoutMs <= 0 || spec.timeoutMs > this.config.maxTimeoutMs))) throw new PtcRuntimeError('ptc-runtime-node: run requires resolved cwd and timeout', 'PTC_RUNTIME_INVALID_ARGUMENT')
    const bindings = validateBindings(spec, this.mode.format)
    const owner = this.mode.retainsState ? spec.stateOwner : undefined
    let worker = owner === undefined ? undefined : this.owners.get(owner)
    if (worker?.closed) {
      const eviction = this.workers.get(worker)?.idleEviction
      if (eviction !== undefined) await eviction
    }
    worker?.assertIdle()
    if (worker && !worker.closed && (worker.policy.mode !== spec.sandboxPolicy.mode
      || worker.policy.workspaceRoot !== spec.sandboxPolicy.workspaceRoot
      || worker.policy.sessionId !== spec.sandboxPolicy.sessionId)) {
      throw new PtcRuntimeError('persistent PTC: release the retained environment before changing its sandbox policy', 'PTC_RUNTIME_CONFLICT')
    }
    // Retained processes keep their launch-time directory grants until release.
    if (!worker || worker.closed) {
      if (worker) this.removeWorker(worker)
      if (spec.signal?.aborted) {
        const reason: unknown = spec.signal.reason
        const message = owner === undefined
          ? (reason instanceof Error ? reason.message : String(reason))
          : 'execution canceled; retained variables were cleared'
        const result = new OutputLedger(this.config.maxOutputBytes).failure([], { kind: 'abort', message })
        return { ...result, sandbox: { mode: spec.sandboxPolicy.mode, denied: false } }
      }
      worker = this.claimStandby(spec.sandboxPolicy, initialization, owner)
      if (worker === undefined) {
        const victim = this.capacityVictim(owner !== undefined)
        if (victim !== undefined) {
          await this.evictWorker(victim)
          // A concurrent preload can occupy the slot before this continuation runs.
          const limit = owner === undefined ? this.pool.hardMaxWorkers : this.pool.currentCap
          if (this.workers.size >= limit) throw this.capacityError(limit)
        }
        worker = this.createWorker(spec.sandboxPolicy, owner !== undefined, initialization, owner, false)
      }
    } else {
      const record = this.workers.get(worker) as WorkerRecord
      this.clearIdleTimer(record)
      record.lastUsedAt = Date.now()
    }
    try { return await worker.run(spec, bindings) } finally {
      if (worker.cleanupComplete) {
        this.removeWorker(worker)
        this.pool.stepDownIfUnderutilized(this.workers.size)
      } else if (owner !== undefined && !worker.closed) {
        this.armIdleTimer(worker)
      }
    }
  }

  /**
   * Release retained state and await its process cleanup.
   * @param owner - Exact object supplied to run.
   * @returns Completion after the owned process and output streams stop.
   */
  async release(owner: object): Promise<void> {
    const worker = this.owners.get(owner)
    if (!worker) return
    this.clearIdleTimer(this.workers.get(worker) as WorkerRecord)
    await worker.dispose()
    this.removeWorker(worker)
    this.pool.stepDownIfUnderutilized(this.workers.size)
  }

  private createWorker(
    policy: SandboxExecutionPolicy,
    retainsState: boolean,
    initialization: string | undefined,
    owner: object | undefined,
    standby: boolean,
  ): ProgramWorker {
    // Direct callers can own mutable policy arrays; the retained process owns its grant snapshot.
    const worker = new ProgramWorker(this.ctx, this.config, {
      ...policy,
      ...policy.additionalWritableRoots === undefined
        ? {}
        : { additionalWritableRoots: [...policy.additionalWritableRoots] },
    }, this.processes, this.mode, retainsState, initialization)
    this.workers.set(worker, { owner, lastUsedAt: Date.now(), idleTimer: undefined, standby, initialization })
    if (owner !== undefined) this.owners.set(owner, worker)
    return worker
  }

  private claimStandby(
    policy: SandboxExecutionPolicy,
    initialization: string | undefined,
    owner: object | undefined,
  ): ProgramWorker | undefined {
    const candidate = this.standby
    if (candidate === undefined || (this.mode.retainsState && owner === undefined)) return undefined
    const record = this.workers.get(candidate)
    if (candidate.closed || candidate.isRunning || record === undefined
      || record.initialization !== initialization || !sameSandboxPolicy(candidate.policy, policy)) {
      return undefined
    }
    this.standby = undefined
    this.clearIdleTimer(record)
    record.standby = false
    record.owner = owner
    record.lastUsedAt = Date.now()
    if (owner !== undefined) this.owners.set(owner, candidate)
    return candidate
  }

  private capacityError(limit: number): PtcRuntimeError {
    return new PtcRuntimeError(
      `ptc-runtime-node: worker capacity (${limit}) reached; wait for an active run or release an idle owner`,
      'PTC_RUNTIME_UNAVAILABLE',
    )
  }

  /** Free slots must be consumed synchronously. Only idle process cleanup can suspend admission. */
  private capacityVictim(forRetained: boolean): ProgramWorker | undefined {
    if (forRetained) {
      if (this.workers.size < this.pool.currentCap) return
      this.pool.recordPressure(Date.now())
      if (this.workers.size < this.pool.currentCap) return
    } else if (this.workers.size < this.pool.hardMaxWorkers) {
      return
    }
    const limit = forRetained ? this.pool.currentCap : this.pool.hardMaxWorkers
    let victim: ProgramWorker | undefined
    let oldest = Number.POSITIVE_INFINITY
    for (const [worker, record] of this.workers) {
      if (worker.isRunning || (worker.closed && !worker.cleanupComplete)) continue
      if (worker.cleanupComplete || record.standby) return worker
      if (record.lastUsedAt < oldest) {
        oldest = record.lastUsedAt
        victim = worker
      }
    }
    if (victim === undefined) throw this.capacityError(limit)
    return victim
  }

  private async evictWorker(worker: ProgramWorker): Promise<void> {
    this.clearIdleTimer(this.workers.get(worker) as WorkerRecord)
    await worker.dispose()
    this.removeWorker(worker)
  }

  private armIdleTimer(worker: ProgramWorker): void {
    const record = this.workers.get(worker) as WorkerRecord
    this.clearIdleTimer(record)
    record.lastUsedAt = Date.now()
    const delay = this.pool.idleTimeoutFor(this.workers.size, this.config.idleTimeoutMs, this.config.elevatedIdleTimeoutMs)
    if (delay === 0) return
    record.idleTimer = setTimeout(() => {
      record.idleTimer = undefined
      if (worker.closed) return
      record.idleEviction = this.evictWorker(worker).then(() => {
        this.pool.stepDownIfUnderutilized(this.workers.size)
      }, (error: unknown) => {
        this.ctx.logger.warn(`ptc-runtime-node: idle worker eviction failed: ${String(error)}`)
      })
    }, delay)
    record.idleTimer.unref()
  }

  private clearIdleTimer(record: WorkerRecord): void {
    if (record.idleTimer !== undefined) {
      clearTimeout(record.idleTimer)
      record.idleTimer = undefined
    }
  }

  private removeWorker(worker: ProgramWorker): void {
    const record = this.workers.get(worker)
    if (record !== undefined) {
      this.clearIdleTimer(record)
      if (record.owner !== undefined && this.owners.get(record.owner) === worker) {
        this.owners.delete(record.owner)
      }
      this.workers.delete(worker)
    }
    if (this.standby === worker) this.standby = undefined
  }
}

/** Erase TypeScript syntax without printing Node's warning for the experimental stripping API, which the host itself uses. */
function stripTypeScript(source: string): string {
  return quietRuntimeCall(() => stripTypeScriptTypes(source))
}

const STRIP_PREFIX = 'async function __dsh_program__() {\n'
const STRIP_SUFFIX = '\n}'
const RETAINED_STATE_INSTRUCTIONS = 'Timeout and cancellation results say whether retained variables were preserved or cleared. Restart, sandbox changes, or process failure clears them. Recreate missing variables and resources; conversation history does not restore state. Earlier mutations and tool effects are not rolled back. Approved sandbox escalations use a fresh environment and discard its variables afterward. Do not redeclare existing let, const, or class names; reuse mutable bindings or choose new names. Await tools and cleanup before the program ends; unfinished tools reject. After completion, timeout, or cancellation, new tool calls are rejected and captured output is discarded; background work may still change state. Await child-process completion before the program ends; raw output belongs to the active evaluation.'
/** Scoped REPL guidance; its output sentence is shared with the other modes. */
function scopedReplMode(outputInstructions: string, disableNodeApi: boolean): ExecutionMode {
  const environmentGuidance = disableNodeApi
    ? 'Module loading (import, require, and module), WebAssembly, Web/network APIs (including fetch), and Node APIs (including process and Buffer) are unavailable.'
    : 'Use await import(...) for modules; require and module are unavailable. Relative import specifiers resolve from the working directory of this environment\'s first program, while process.cwd() and relative file paths follow each program\'s working directory. Direct filesystem access follows the environment\'s launch-time sandbox policy; process.env starts empty.'
  return {
    format: 'scoped-repl',
    retainsState: true,
    executionInstructions: 'The program contains TypeScript REPL statements; only erasable syntax is accepted, with no enum or namespaces. Type annotations are advisory. Top-level declarations and await are supported; top-level return is not supported. ' + outputInstructions + ' The program runs in strict mode: assigning an undeclared name throws, so use globalThis for intentional globals; eval and new Function are unavailable. Variables, functions, and imported modules remain in memory for this Agent across calls. Each call runs one program in its own top-level scope. Its top-level let, const, var, class, and function declarations, and the names it received from earlier programs, are copied into the top-level scope of later programs: later programs receive copies of these variables, not references to them, so an object they hold is still shared. In one program, either use a copied name or declare it again; do not declare a name and also use its copied value. Assigning to a copied name, even one declared with const, changes only this program\'s copy, which later programs receive. Do not declare var inside blocks; a block-level var changes which value later programs copy. Functions and still-running code from earlier programs keep the values they captured, and assignments they make later are not copied; keep shared mutable state in objects. If a program fails before a declaration of an existing name finishes, later programs keep that name\'s earlier value. ' + environmentGuidance + ' Timeout and cancellation results say whether retained variables were preserved or cleared. Restart, sandbox changes, or process failure clears them. Recreate missing variables and resources; conversation history does not restore state. Earlier mutations and tool effects are not rolled back. Approved sandbox escalations use a fresh environment and discard its variables afterward. Await tools and cleanup before the program ends; unfinished tools reject. After completion, timeout, or cancellation, new tool calls are rejected and captured output is discarded; background work may still change state. Await child-process completion before the program ends; raw output belongs to the active evaluation.',
    stripTypes: stripTypeScript,
  }
}

function resolveMode(config: ResolvedConfig): ExecutionMode {
  const outputInstructions = 'Use inspect(...values) to display output. Do not use console.'
    + ' Use the raw form of a template literal only for short text whose backslashes must stay exactly as written, such as a regular expression;'
    + ' write other text, in particular file contents and commands, as ordinary strings.'
    + ' Write file contents as an array of quoted strings, one line each, joined with newlines; never as one template literal.'
  const disableNodeApi = config.disableNodeApi
  switch (config.executionMode) {
    case 'per-call': return {
      format: 'function-body',
      retainsState: false,
      executionInstructions: 'The program is the body of an async TypeScript function; only erasable syntax is accepted, with no enum or namespaces. Type annotations are advisory. Top-level await and return are supported. ' + outputInstructions + ' Each call runs in a fresh Node process. Node APIs are available through await import(...). Relative paths use the supplied working directory; process.env starts empty. Direct filesystem access follows this execution\'s sandbox policy.',
      stripTypes(program) {
        const stripped = stripTypeScript(STRIP_PREFIX + program + STRIP_SUFFIX)
        return stripped.slice(STRIP_PREFIX.length, stripped.length - STRIP_SUFFIX.length)
      },
    }
    case 'persistent-in-memory': {
      if (config.replScoped) return scopedReplMode(outputInstructions, disableNodeApi)
      const environmentGuidance = disableNodeApi
        ? 'Module loading (import, require, and module), Web/network APIs (including fetch), and Node APIs (including process and Buffer) are unavailable. '
        : 'Use await import(...) for modules. Direct filesystem access follows the environment\'s launch-time sandbox policy; process.env starts empty. '
      return {
        format: 'repl',
        retainsState: true,
        executionInstructions: 'The program contains TypeScript REPL statements; only erasable syntax is accepted, with no enum or namespaces. Type annotations are advisory. Top-level declarations and await are supported; top-level return is not supported. ' + outputInstructions + ' Variables, functions, and imported modules remain in memory for this Agent across calls. ' + environmentGuidance + RETAINED_STATE_INSTRUCTIONS,
        stripTypes: stripTypeScript,
      }
    }
    case 'vm-script': {
      let lifetime = 'Each call runs in a fresh Node process.'
      if (config.scriptPersistence) {
        lifetime = 'Variables, functions, and imported modules remain in memory for this Agent across calls.'
      } else if (disableNodeApi) {
        lifetime = 'Each call runs in a fresh JavaScript environment.'
      }
      let environmentGuidance: string
      if (disableNodeApi) {
        environmentGuidance = 'Module loading (import, require, and module), eval, new Function, WebAssembly, Web/network APIs (including fetch), and Node APIs (including process and Buffer) are unavailable.'
      } else {
        const sandboxScope = config.scriptPersistence
          ? 'Direct filesystem access follows the environment\'s launch-time sandbox policy; process.env starts empty.'
          : 'Direct filesystem access follows this execution\'s sandbox policy; process.env starts empty.'
        environmentGuidance = 'Use await import(...) for modules. Relative paths use the supplied working directory. ' + sandboxScope
      }
      const asynchronousFailure = 'Await asynchronous work: uncaught async errors fail the call.'
      const recovery = config.scriptPersistence
        ? ' ' + RETAINED_STATE_INSTRUCTIONS + ' If a native top-level let, const, or class initializer throws, its name may remain permanently uninitialized; use a new name or restart the environment.'
        : ''
      return {
        format: 'script',
        retainsState: config.scriptPersistence,
        executionInstructions: 'The program contains TypeScript script statements; only erasable syntax is accepted, with no enum or namespaces. Type annotations are advisory. Top-level declarations and await are supported; top-level return is not supported. ' + outputInstructions + ' The final expression is awaited if it is a Promise. ' + lifetime + ' ' + environmentGuidance + ' ' + asynchronousFailure + ' Values from bindings and imports can belong to another realm; use Array.isArray for arrays and the supplied binding error classes for failures, because instanceof Array or Error may be false.' + recovery,
        stripTypes: stripTypeScript,
      }
    }
    /* v8 ignore next -- Loader validates the closed execution-mode union before selection. */
    default: return assertNever(config.executionMode)
  }
}
