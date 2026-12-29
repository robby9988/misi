import { existsSync } from 'node:fs'
import { mkdtemp, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { describe, expect, it, onTestFinished } from 'vitest'
import { runWindowsJob, twoProcessorMask } from './memory-pressure/windows-job.ts'
import {
  MEMORY_PRESSURE_FILES,
  memoryLimitViolation,
  memoryPressureMachine,
  memoryScopeCommand,
} from './run-memory-pressure-bench.ts'

const root = resolve(import.meta.dirname, '..')

describe('memory-pressure benchmark launcher', () => {
  it('selects existing benchmark files', () => {
    for (const file of MEMORY_PRESSURE_FILES) expect(existsSync(resolve(root, file)), file).toBe(true)
  })

  it('accepts only the modeled machines', () => {
    expect(memoryPressureMachine('4g')).toBe('4g')
    expect(memoryPressureMachine('8g')).toBe('8g')
    expect(() => memoryPressureMachine('16g')).toThrow('usage')
    expect(() => memoryPressureMachine(undefined)).toThrow('usage')
  })

  it('confines the command to the machine memory without swap', () => {
    expect(memoryScopeCommand('4g', ['node', 'x.js'])).toEqual([
      'systemd-run', '--user', '--scope', '--quiet', '-p', 'MemoryMax=4G', '-p', 'MemorySwapMax=0', '--', 'node', 'x.js',
    ])
  })

  it('accepts only a cgroup capped at the machine size without swap', () => {
    const capped = { max: '4294967296', swapMax: '0', constrained: 4 * 1024 ** 3 }
    expect(memoryLimitViolation('4g', capped)).toBeUndefined()
    for (const limits of [
      { ...capped, max: 'max' },
      { ...capped, max: '8589934592' },
      { ...capped, swapMax: 'max' },
      { ...capped, swapMax: '4294967296' },
      { ...capped, constrained: 2 * 1024 ** 3 },
    ]) {
      expect(memoryLimitViolation('4g', limits)).toContain('does not cap 4g without swap')
    }
  })
})

describe('Windows memory-pressure processor selection', () => {
  it('selects two cores within the allowed mask even across high processor numbers', () => {
    expect(twoProcessorMask(0xfn, [0xcn, 0x3n])).toBe(0x5n)
    const high = 1n << 63n
    expect(twoProcessorMask(high | 0x2n, [0x3n, 0xcn, high])).toBe(high | 0x2n)
    expect(() => twoProcessorMask(0xcn, [0xcn, 0x3n])).toThrow('two available processor cores')
  })
})

describe.skipIf(process.platform !== 'win32' || process.arch !== 'x64')('Windows memory-pressure Job', () => {
  async function privateCommand(source: string) {
    const cwd = await mkdtemp(join(tmpdir(), 'dsh-job-test-'))
    onTestFinished(() => rm(cwd, { recursive: true, force: true, maxRetries: 5 }))
    return { cwd, env: { SystemRoot: process.env.SystemRoot, TEMP: cwd, TMP: cwd }, timeoutMs: 30_000, args: ['-e', source] }
  }

  it.each([4, 8])('accounts for a child and its descendant at %i GiB', async (gib) => {
    const command = await privateCommand(`
      const { execFileSync } = require('node:child_process')
      const child = execFileSync(process.execPath, ['-p', 'require("node:os").availableParallelism()'], { windowsHide: true })
      console.log(require('node:os').availableParallelism(), Number(child))
    `)
    const limit = gib * 1024 ** 3
    const result = await runWindowsJob(command, limit)
    expect(result).toMatchObject({ status: 0, limitBytes: limit, activeProcesses: 0, terminatedProcesses: 0 })
    expect(result.stdout.trim()).toBe('2 2')
    expect(result.processes).toBeGreaterThanOrEqual(3)
    expect(result.peakJobMemoryBytes).toBeGreaterThan(0)
  })

  it('propagates a failure and drains a detached descendant before returning', async () => {
    const command = await privateCommand(`
      const child = require('node:child_process').spawn(process.execPath, ['-e', 'setTimeout(() => {}, 30000)'], {
        windowsHide: true, detached: true, stdio: 'ignore',
      })
      child.unref()
      console.log(child.pid)
      process.exitCode = 27
    `)
    const result = await runWindowsJob(command, 4 * 1024 ** 3)
    expect(result).toMatchObject({ status: 27, activeProcesses: 0 })
    expect(result.terminatedProcesses).toBeGreaterThanOrEqual(1)
    const pid = Number(result.stdout)
    expect(pid).toBeGreaterThan(0)
    expect(() => process.kill(pid, 0)).toThrow(expect.objectContaining({ code: 'ESRCH' }))
  })

  it('reports timeout independently from the direct process exit code', async () => {
    const command = await privateCommand('setTimeout(() => {}, 30000)')
    await expect(runWindowsJob({ ...command, timeoutMs: 50 }, 4 * 1024 ** 3)).rejects.toThrow('timed out')
  })
})
