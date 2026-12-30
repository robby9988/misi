/** Durable local experiment records. Regrading never edits original verdicts. */
import { createHash, randomUUID } from 'node:crypto'
import { execFileSync } from 'node:child_process'
import { linkSync, readdirSync, readFileSync, renameSync, unlinkSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import { z } from 'zod'
import { lookupModes, type RunRow } from './types.ts'

const count = z.number().int().nonnegative()
const cell = z.object({
  management: z.enum(['available', 'prompted']).optional(),
  caseId: z.string().regex(/^(?:T\d{2}|W(?:0[1-9]|1[0-2]))$/), seed: count, sample: z.enum(['development', 'holdout']),
  variant: z.enum(['A', 'B', 'C', 'D']),
})
const mode = z.enum(['scripted', 'live'])
const manifest = z.object({
  version: z.literal(1), mode, cells: z.array(cell).min(1),
  lookup: z.enum(lookupModes).optional(),
  revision: z.string(), diff: z.string(), evaluator: z.string(), profile: z.string(), model: z.string(),
})
const result = cell.extend({
  cacheReadTokens: count.nullable().optional(),
  attempts: z.array(z.object({
    phase: count, startMs: count, elapsedMs: count, toolTextBytes: count,
    requestBytes: count.optional(),
    declared: z.array(z.string()).optional(), loadable: z.array(z.string()).optional(),
    changedToolMessages: count.optional(), priorReadVisible: z.boolean().optional(),
    servedModel: z.string().trim().min(1).optional(),
    inputTokens: count.nullable(), outputTokens: count.nullable(),
  })).optional(),
  runId: z.uuid(), mode, elapsedMs: count, cost: z.number().nonnegative().nullable(),
  status: z.enum(['passed', 'failed', 'skipped', 'budget', 'error', 'timeout']),
  reasons: z.array(z.string()),
  observation: z.object({
    skillEvidence: z.object({ initialText: z.string(), declared: z.boolean(), calls: z.array(z.string()) }).optional(),
    work: z.object({
      snapshots: z.array(z.record(z.string(), z.string())),
      actions: z.array(z.object({
        callId: z.string().optional(), name: z.string(), args: z.string(), phase: count, error: z.boolean(), seq: count,
      })),
      resumed: z.boolean(), overlap: z.boolean(), runningAtWrite: z.boolean().optional(),
    }).optional(),
    sessionId: z.string(), answers: z.array(z.string()), changes: z.array(z.string()),
    requests: count, inputTokens: count.nullable(), outputTokens: count.nullable(),
    tools: z.array(z.object({ name: z.string(), seq: count, error: z.boolean(), phase: count.optional(), text: z.string().optional() })),
  }).nullable(),
})

/** Versioned experiment matrix and code identity. */
export type Manifest = z.infer<typeof manifest>

/**
 * Capture the checked-out code and task definitions without retaining file contents.
 * @returns Revision, tracked diff digest, fixture implementation digest and preset digest.
 */
export function identity() {
  const digest = (bytes: Buffer) => createHash('sha256').update(bytes).digest('hex')
  const evaluator = createHash('sha256')
  for (const file of ['types', 'runs', 'cases', 'skills', 'host', 'live', 'report', 'cli', 'records', 'work', 'work-code', 'work-data', 'work-flow', 'work-host', 'work-report']) {
    evaluator.update(readFileSync(join(import.meta.dirname, file + '.ts')))
  }
  return {
    revision: execFileSync('git', ['rev-parse', 'HEAD'], { encoding: 'utf8' }).trim(),
    diff: digest(execFileSync('git', ['diff', '--no-ext-diff', '--no-textconv', 'HEAD', '--', 'packages', 'scripts', 'apps/cli', 'package.json'],
      { maxBuffer: 64 * 1024 * 1024 })),
    evaluator: evaluator.digest('hex'),
    profile: digest(readFileSync('packages/bundle/desktop-app/presets/adaptive.patch.yml')),
  }
}

/**
 * Publish a complete local file on the destination volume.
 * @param file - Destination in a run directory.
 * @param value - Markdown or serializable experiment data.
 */
export function publish(file: string, value: unknown): void {
  const temporary = file + '.' + randomUUID() + '.tmp'
  writeFileSync(temporary, typeof value === 'string' ? value : JSON.stringify(value, null, 2) + '\n',
    { flag: 'wx', mode: 0o600 })
  if (file.endsWith('.json')) {
    // Concurrent resumes can publish each completed cell only once.
    try {
      linkSync(temporary, file)
    } finally {
      unlinkSync(temporary)
    }
  } else {
    renameSync(temporary, file)
  }
}

/**
 * Load a contiguous prefix of completed tasks and verify its matrix coordinates.
 * @param directory - Local run directory.
 * @returns Validated plan and completed observations.
 */
export function readRun(directory: string): { plan: Manifest; rows: RunRow[] } {
  const plan = manifest.parse(JSON.parse(readFileSync(join(directory, 'plan.json'), 'utf8')))
  if (plan.cells.some(cell => cell.caseId.startsWith('W')) &&
    (plan.lookup || plan.cells.some(cell => !cell.caseId.startsWith('W') || cell.variant !== 'D'))) {
    throw new Error('Workspace runs require an isolated D matrix')
  }
  const rows: RunRow[] = []
  const completed = readdirSync(directory).filter(name => /^\d+\.json$/u.test(name))
  for (const [index, expected] of plan.cells.entries()) {
    let text: string
    try {
      text = readFileSync(join(directory, String(index) + '.json'), 'utf8')
    } catch (error) {
      if (error instanceof Error && 'code' in error && error.code === 'ENOENT') break
      throw error
    }
    const row = result.parse(JSON.parse(text))
    if (row.mode !== plan.mode || JSON.stringify(cell.parse(row)) !== JSON.stringify(expected)) {
      throw new Error('Experiment record does not match plan at index ' + String(index))
    }
    rows.push(row)
  }
  if (completed.length !== rows.length) throw new Error('Noncontiguous or unexpected experiment records')
  return { plan, rows }
}
