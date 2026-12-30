/** Fixed workspace operations for benchmark agents. Submitted source is data only. @module */
import { readFile, writeFile } from 'node:fs/promises'
import { join } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import type { Context } from '@deepseek-ai/cordis'
import type { Agent } from '@deepseek-ai/dsh-agent'
import type { JobId, JobOutcome } from '@deepseek-ai/dsh-jobs'
import type { ToolDefinition } from '@deepseek-ai/dsh-tools'
import { z } from 'zod'
import type { WorkEvidence, WorkFixture } from './types.ts'

declare module '@deepseek-ai/dsh-jobs' {
  interface JobKindMap {
    'eval-check': 'eval-check'
  }
}

const output: ToolDefinition['output'] = {
  schema: { type: 'string' },
  render: (_args, value) => [{ type: 'text', text: typeof value === 'string' ? value : JSON.stringify(value) }],
}
const edit = z.strictObject({ path: z.string(), text: z.string().max(65_536) })

/**
 * Read exactly the fixture inventory. The test runner owns all paths.
 * @param workspace - Temporary per-cell directory.
 * @param fixture - Original names and expected permissions.
 * @returns Current file contents.
 */
export async function projectFiles(workspace: string, fixture: WorkFixture): Promise<Record<string, string>> {
  const entries = await Promise.all(Object.keys(fixture.initial).map(async name =>
    [name, await readFile(join(workspace, name), 'utf8')] as const))
  return Object.fromEntries(entries)
}

/**
 * Install bounded writes and checks inside one Agent scope. A background check
 * uses the start-time snapshot and retains its result until the owner collects it.
 * @param ctx - Temporary Agent context.
 * @param agent - Job owner.
 * @param workspace - Directory created by the harness.
 * @param fixture - Task-local file inventory and checker.
 * @param evidence - Session-backed task observations.
 * @param background - Whether this case exercises the job controller.
 */
export function installWorkTools(
  ctx: Context, agent: Agent, workspace: string, fixture: WorkFixture, evidence: WorkEvidence, background: boolean,
): void {
  const check = (files: Record<string, string>) => fixture.check(files) ? 'PASS' : 'FAIL'
  let job: JobId | undefined
  let collected = false
  ctx.tools.register({
    name: 'work_write', loading: { mode: 'eager' }, description: 'Replace one writable project file with its complete UTF-8 text. Limit 65536 UTF-16 units.',
    parameters: {
      type: 'object', additionalProperties: false, required: ['path', 'text'],
      properties: { path: { type: 'string', enum: fixture.writable }, text: { type: 'string' } },
    },
    output,
    async execute(args, exec) {
      const { path, text } = edit.parse(args)
      if (!fixture.writable.includes(path) || !Object.hasOwn(fixture.initial, path)) throw new Error('File outside writable set')
      await writeFile(join(workspace, path), text, { signal: exec.signal })
      if (job && !collected) {
        evidence.overlap = true
        if (ctx.jobs.get(job, agent.id).status === 'running') evidence.runningAtWrite = true
      }
      return 'OK'
    },
  })
  ctx.tools.register({
    name: 'work_check', loading: { mode: 'eager' }, description: 'Run the fixed acceptance checks against current project files. Returns PASS or FAIL.',
    parameters: { type: 'object', properties: {}, additionalProperties: false }, output,
    async execute() { return check(await projectFiles(workspace, fixture)) },
  })
  if (!background) return
  ctx.jobs.attachController('agent-eval')
  ctx.tools.register({
    name: 'work_start', loading: { mode: 'eager' }, description: 'Start one background check of the current snapshot. Continue independent edits before work_wait.',
    parameters: { type: 'object', properties: {}, additionalProperties: false }, output,
    async execute() {
      if (job) throw new Error('Background check already started')
      const files = await projectFiles(workspace, fixture)
      evidence.runningAtWrite = false
      job = ctx.jobs.start({
        owner: agent.id, kind: 'eval-check', label: 'Workspace baseline',
        run() {
          const stop = new AbortController()
          const done = async (): Promise<JobOutcome> => {
            try {
              await delay(1000, undefined, { signal: stop.signal })
              return { status: 'completed', result: check(files) }
            } catch (error) {
              if (stop.signal.aborted) return { status: 'killed' }
              return { status: 'failed', detail: error instanceof Error ? error.name : 'check failed' }
            }
          }
          return { cancel: () => { stop.abort() }, done: done() }
        },
      })
      return 'STARTED'
    },
  })
  ctx.tools.register({
    name: 'work_wait', loading: { mode: 'eager' }, description: 'Collect the initial background result once. Use work_check for the final project.',
    parameters: { type: 'object', properties: {}, additionalProperties: false }, output,
    async execute(_args, exec) {
      if (!job) throw new Error('Start a check first')
      const view = await ctx.jobs.wait(job, 10_000, agent.id, exec.signal)
      if (view.status !== 'completed') throw new Error('Check has not completed successfully')
      const value = ctx.jobs.read(job, agent.id).result
      if (!value) throw new Error('Check already collected')
      collected = true
      return value
    },
  })
}
