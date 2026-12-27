/** Manual Windows checks using prebuilt Node workers and isolated profile directories. */

import assert from 'node:assert/strict'
import { mkdtemp, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { GIB, resolveMemoryProfile } from '@deepseek-ai/dsh-memory-profile'
import { writeSyntheticRetrySession } from '../../benchmarks/session-open/synthetic-retry-session.ts'
import { STDOUT_BYTES, RETAINED_BYTES } from '../../benchmarks/subprocess-spill/workload.ts'
import { DUPLICATE_CALLS } from '../../benchmarks/tool-scheduling/workload.ts'
import { runWindowsJob } from './windows-job.ts'

const SCENARIOS = ['headless-config', 'first-history', 'duplicate-read', 'stdout-spill'] as const
type Scenario = typeof SCENARIOS[number]

/**
 * Keep the CLI, tool workspaces, and subprocess temp files inside a per-sample root.
 * @param cwd - Private sample directory.
 * @returns Child environment with the low hardware tier and no inherited runtime options.
 */
export function memoryBenchEnvironment(cwd: string): NodeJS.ProcessEnv {
  return {
    SystemRoot: process.env.SystemRoot, WINDIR: process.env.WINDIR, ComSpec: process.env.ComSpec,
    PATH: process.env.PATH, PATHEXT: process.env.PATHEXT, TEMP: cwd, TMP: cwd,
    HOME: cwd, USERPROFILE: cwd, APPDATA: cwd, LOCALAPPDATA: cwd,
    MISI_HOME: join(cwd, 'home'), DSH_HOME: join(cwd, 'home'), DSH_AGENTS_HOME: join(cwd, 'agents'),
    DSH_MEMORY_TIER: 'low', NO_COLOR: '1',
  }
}

function record(value: unknown): Record<string, unknown> {
  assert.ok(value !== null && typeof value === 'object' && !Array.isArray(value), 'Expected a benchmark report object')
  return value as Record<string, unknown>
}

function verifyOutput(scenario: Scenario, stdout: string, processes: number, expectedRecords: number | undefined) {
  if (scenario === 'headless-config') {
    assert.ok(stdout.includes('@deepseek-ai/dsh-headless'), 'Expected the shipped headless bundle')
    return { configBytes: Buffer.byteLength(stdout) }
  }
  const row = record(JSON.parse(stdout))
  if (scenario === 'first-history') {
    assert.equal(row.scenario, scenario)
    assert.equal(row.events, expectedRecords)
    return row
  }
  assert.equal(record(row.environment).parallelism, 2)
  assert.equal(row.mode, 'on')
  if (scenario === 'duplicate-read') {
    assert.equal(row.scenario, scenario)
    assert.equal(row.calls, DUPLICATE_CALLS)
    assert.equal(row.acquisitions, 1)
    // Worker fingerprints include absolute package paths.
    const { runtime: _runtime, ...measurements } = row
    return measurements
  }
  const output = record(row.output)
  assert.equal(output.spilledBytes, STDOUT_BYTES)
  assert.equal(output.retainedBytes, RETAINED_BYTES)
  assert.ok(processes >= 3, 'Expected the stdout producer in the Job')
  return row
}

/**
 * Check a CLI cold start, retry-heavy history, duplicate reads, and complete stdout spill.
 * @param root - Repository with built libraries, CLI, and benchmark workers.
 * @param gib - Job-wide commit limit in GiB.
 * @returns Zero after all worker reports and Job exits have been verified.
 */
export async function runWindowsMemoryBench(root: string, gib: 4 | 8): Promise<number> {
  const limit = gib * GIB
  const profile = resolveMemoryProfile({ totalMemoryBytes: limit, availableParallelism: 2 })
  const heapFlag = `--max-old-space-size=${String(profile.hostHeapMb)}`
  const worker = (name: string) => join(root, 'benchmarks', '.dsh-build', name, `${name}.worker.js`)
  for (const scenario of SCENARIOS) {
    const cwd = await mkdtemp(join(tmpdir(), 'dsh-memory-'))
    try {
      let args: string[]
      let expectedRecords: number | undefined
      switch (scenario) {
        case 'headless-config':
          args = [join(root, 'apps/cli/lib/bin.js'), '--profile', 'headless', '--dump-default-config']
          break
        case 'first-history': {
          const facts = await writeSyntheticRetrySession(cwd, { turns: 20, retriesPerTurn: 500 })
          expectedRecords = facts.events
          args = ['--expose-gc', worker('session-open'), cwd, scenario]
          break
        }
        case 'duplicate-read':
          args = ['--expose-gc', worker('tool-scheduling'), scenario, 'on', cwd]
          break
        case 'stdout-spill':
          args = ['--expose-gc', worker('subprocess-spill'), 'on', cwd]
          break
      }
      const { stdout, ...result } = await runWindowsJob({
        cwd, env: memoryBenchEnvironment(cwd), args: [heapFlag, ...args], timeoutMs: 60_000,
      }, limit)
      const name = `memory-pressure/${String(gib)}g/${scenario}`
      if (result.status !== 0) {
        console.error(JSON.stringify({ benchmark: name, ...result }))
        return result.status
      }
      assert.equal(result.activeProcesses, 0)
      assert.ok(result.peakJobMemoryBytes > 0)
      const report = verifyOutput(scenario, stdout, result.processes, expectedRecords)
      console.log(JSON.stringify({ benchmark: name, tier: profile.tier, oldSpaceMiB: profile.hostHeapMb, ...result, report }))
    } finally {
      await rm(cwd, { recursive: true, force: true, maxRetries: 5 })
    }
  }
  return 0
}
