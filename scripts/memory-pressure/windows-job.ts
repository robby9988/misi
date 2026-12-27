/** Supervise a plain Node workload and its descendants in a Windows x64 Job. */

import { spawn } from 'node:child_process'
import { join } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import {
  ERROR_INSUFFICIENT_BUFFER, extendWin32ProcessBindings, isNullPtr, throwLastError, throwWin32, type NativePtr,
} from '@deepseek-ai/dsh-win32-process'

// winnt.h x64: JOBOBJECT_EXTENDED_LIMIT_INFORMATION and JOBOBJECT_BASIC_ACCOUNTING_INFORMATION.
const EXTENDED = 9
const ACCOUNTING = 1
const EXTENDED_BYTES = 144
const ACCOUNTING_BYTES = 48
const LIMIT_FLAGS_OFFSET = 16
const AFFINITY_OFFSET = 48
const JOB_MEMORY_OFFSET = 120
const PEAK_JOB_MEMORY_OFFSET = 136
const TOTAL_PROCESSES_OFFSET = 36
const ACTIVE_PROCESSES_OFFSET = 40
const LIMIT_AFFINITY = 0x10
const LIMIT_JOB_MEMORY = 0x200
const KILL_ON_CLOSE = 0x2000
const FLAGS = LIMIT_AFFINITY | LIMIT_JOB_MEMORY | KILL_ON_CLOSE
const PROCESS_SET_QUOTA = 0x100
const PROCESS_TERMINATE = 0x1
const PROCESS_QUERY_LIMITED_INFORMATION = 0x1000

interface JobApi {
  currentProcess(): NativePtr
  openProcess(access: number, inherit: number, pid: number): NativePtr | null
  affinity(handle: NativePtr, processMask: Buffer, systemMask: Buffer): number
  topology(information: Buffer | null, bytes: Buffer): number
  query(job: NativePtr, kind: number, record: Buffer, size: number, written: null): number
  terminateJob(job: NativePtr, code: number): number
}

function bindings() {
  return extendWin32ProcessBindings<JobApi>(({ bind, kernel32 }) => ({
    currentProcess: bind(kernel32, 'GetCurrentProcess', 'void *', []),
    openProcess: bind(kernel32, 'OpenProcess', 'void *', ['uint32', 'int', 'uint32']),
    affinity: bind(kernel32, 'GetProcessAffinityMask', 'int', ['void *', 'void *', 'void *']),
    topology: bind(kernel32, 'GetLogicalProcessorInformation', 'int', ['void *', 'void *']),
    query: bind(kernel32, 'QueryInformationJobObject', 'int', ['void *', 'int', 'void *', 'uint32', 'void *']),
    terminateJob: bind(kernel32, 'TerminateJobObject', 'int', ['void *', 'uint32']),
  }))
}

type Api = ReturnType<typeof bindings>

function affinity(api: Api, handle: NativePtr): bigint {
  const mask = Buffer.alloc(8)
  if (!api.affinity(handle, mask, Buffer.alloc(8))) throwLastError(api, 'GetProcessAffinityMask')
  return mask.readBigUInt64LE()
}

/**
 * Pick one allowed hardware thread per physical core in the current processor group.
 * @param allowed - Process affinity in its processor group.
 * @param cores - Windows RelationProcessorCore masks.
 * @returns Two logical processors on distinct cores in ascending mask order.
 */
export function twoProcessorMask(allowed: bigint, cores: readonly bigint[]): bigint {
  let candidates = 0n
  for (const core of cores) {
    const available = core & allowed
    candidates |= available & -available
  }
  const first = candidates & -candidates
  const remaining = candidates ^ first
  if (remaining === 0n) throw new Error('Windows memory pressure requires two available processor cores')
  return first | (remaining & -remaining)
}

function processorMask(api: Api): bigint {
  const bytes = Buffer.alloc(4)
  api.topology(null, bytes)
  const error = api.getLastError()
  if (error !== ERROR_INSUFFICIENT_BUFFER) throwWin32(api, 'GetLogicalProcessorInformation', error)
  const records = Buffer.alloc(bytes.readUInt32LE())
  if (!api.topology(records, bytes)) throwLastError(api, 'GetLogicalProcessorInformation')
  // x64 SYSTEM_LOGICAL_PROCESSOR_INFORMATION contains an ULONG_PTR, relationship and 16-byte union.
  const size = bytes.readUInt32LE()
  if (size % 32 !== 0) throw new Error('Unexpected x64 processor information length')
  const cores: bigint[] = []
  for (let offset = 0; offset < size; offset += 32) {
    if (records.readUInt32LE(offset + 8) === 0) cores.push(records.readBigUInt64LE(offset))
  }
  return twoProcessorMask(affinity(api, api.currentProcess()), cores)
}

function query(api: Api, job: NativePtr, kind: typeof EXTENDED | typeof ACCOUNTING): Buffer {
  const record = Buffer.alloc(kind === EXTENDED ? EXTENDED_BYTES : ACCOUNTING_BYTES)
  if (!api.query(job, kind, record, record.length, null)) throwLastError(api, 'QueryInformationJobObject')
  return record
}

function configure(api: Api, job: NativePtr, limit: number, mask: bigint): void {
  const limits = Buffer.alloc(EXTENDED_BYTES)
  limits.writeUInt32LE(FLAGS, LIMIT_FLAGS_OFFSET)
  limits.writeBigUInt64LE(mask, AFFINITY_OFFSET)
  limits.writeBigUInt64LE(BigInt(limit), JOB_MEMORY_OFFSET)
  if (!api.setInformationJobObject(job, EXTENDED, limits, limits.length)) throwLastError(api, 'SetInformationJobObject')
  const actual = query(api, job, EXTENDED)
  if (actual.readUInt32LE(LIMIT_FLAGS_OFFSET) !== FLAGS
    || actual.readBigUInt64LE(AFFINITY_OFFSET) !== mask
    || actual.readBigUInt64LE(JOB_MEMORY_OFFSET) !== BigInt(limit)) {
    throw new Error('Windows did not apply the requested Job limits')
  }
}

function close(api: Api, handle: NativePtr): void {
  if (!api.closeHandle(handle)) throwLastError(api, 'CloseHandle')
}

/** A private working directory and complete environment for one bounded Node command. */
export interface JobCommand {
  readonly cwd: string
  readonly env: NodeJS.ProcessEnv
  readonly args: readonly string[]
  readonly timeoutMs: number
}

interface Output {
  readonly wallMs: number
  readonly stdout: string
}

async function launch(api: Api, job: NativePtr, mask: bigint, command: JobCommand) {
  const child = spawn(process.execPath, [join(import.meta.dirname, 'relay.ts'), ...command.args], {
    cwd: command.cwd, env: command.env, windowsHide: true,
    stdio: ['ignore', 'ignore', 'inherit', 'ipc'],
  })
  let output: Output | undefined
  let failure: Error | undefined
  let assigned = false
  const closed = new Promise<number | null>(resolve => child.once('close', resolve))
  const abort = (error: Error): void => {
    if (failure !== undefined) return
    failure = error
    if (assigned && api.terminateJob(job, 1)) return
    if (child.pid !== undefined) child.kill()
  }
  child.on('error', abort)
  const deadline = setTimeout(() => { abort(new Error('Windows memory benchmark timed out')) }, command.timeoutMs)
  let handle: NativePtr | null = null
  try {
    if (child.pid !== undefined) {
      handle = api.openProcess(PROCESS_SET_QUOTA | PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION, 0, child.pid)
      if (isNullPtr(handle)) throwLastError(api, 'OpenProcess')
      const relay = handle
      // A round trip after OpenProcess confirms that this pinned PID still belongs to the IPC peer.
      child.on('message', (message: unknown) => {
        try {
          if (failure !== undefined) return
          if (!assigned && message === 'ready') {
            if (!api.assignProcessToJobObject(job, relay)) throwLastError(api, 'AssignProcessToJobObject')
            assigned = true
            if (affinity(api, relay) !== mask) throw new Error('Windows applied a different process affinity')
            child.send('start')
          } else if (assigned && output === undefined && typeof message === 'object' && message !== null
            && 'wallMs' in message && typeof message.wallMs === 'number' && Number.isFinite(message.wallMs) && message.wallMs >= 0
            && 'stdout' in message && typeof message.stdout === 'string') {
            output = { wallMs: message.wallMs, stdout: message.stdout }
          } else throw new Error('Unexpected memory benchmark relay message')
        } catch (error) {
          abort(error instanceof Error ? error : new Error(String(error)))
        }
      })
      child.send('probe')
    }
    const status = await closed
    if (failure !== undefined) throw failure
    if (status === null || output === undefined) throw new Error(`Memory benchmark relay failed (status ${String(status)})`)
    return { status, ...output }
  } finally {
    clearTimeout(deadline)
    if (child.exitCode === null && child.signalCode === null && child.pid !== undefined) child.kill()
    await closed
    if (!isNullPtr(handle)) close(api, handle)
  }
}

async function drain(api: Api, job: NativePtr): Promise<number> {
  const remaining = query(api, job, ACCOUNTING).readUInt32LE(ACTIVE_PROCESSES_OFFSET)
  if (remaining === 0) return 0
  if (!api.terminateJob(job, 1)) throwLastError(api, 'TerminateJobObject')
  const deadline = performance.now() + 5_000
  while (query(api, job, ACCOUNTING).readUInt32LE(ACTIVE_PROCESSES_OFFSET) !== 0) {
    if (performance.now() >= deadline) throw new Error('Windows Job still has active processes after termination')
    await delay(10)
  }
  return remaining
}

/**
 * Assign an inert relay before starting Node so the workload inherits both limits from its first allocation.
 * @param command - Node arguments and private execution context.
 * @param limitBytes - Job-wide committed memory ceiling.
 * @returns Command output, wall time and kernel accounting through process-tree exit.
 */
export async function runWindowsJob(command: JobCommand, limitBytes: number) {
  if (process.platform !== 'win32' || process.arch !== 'x64') throw new Error('Windows memory pressure requires Windows x64')
  const api = bindings()
  const mask = processorMask(api)
  const job = api.createJobObjectW(null, null)
  if (isNullPtr(job)) throwLastError(api, 'CreateJobObjectW')
  try {
    configure(api, job, limitBytes, mask)
    let outcome
    let remaining
    try {
      outcome = await launch(api, job, mask, command)
    } finally {
      remaining = await drain(api, job)
    }
    const accounting = query(api, job, ACCOUNTING)
    const processes = accounting.readUInt32LE(TOTAL_PROCESSES_OFFSET)
    if (processes < 2) throw new Error('Windows Job did not account for the benchmark child')
    if (remaining > 0 && outcome.status === 0) throw new Error(`Successful benchmark left ${String(remaining)} live Job members`)
    return {
      ...outcome,
      limitBytes, affinityMask: `0x${mask.toString(16)}`, processes,
      activeProcesses: accounting.readUInt32LE(ACTIVE_PROCESSES_OFFSET), terminatedProcesses: remaining,
      peakJobMemoryBytes: Number(query(api, job, EXTENDED).readBigUInt64LE(PEAK_JOB_MEMORY_OFFSET)),
    }
  } finally {
    close(api, job)
  }
}
