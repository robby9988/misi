/**
 * Model-facing `job_output`, `job_list`, and `job_kill` tools over
 * `ctx.jobs`. Loading the plugin attaches the controller required by
 * producers. It also delivers completions the model has not already
 * collected to the owning agent: injected into a busy owner's next step, or
 * opening a turn on an idle one under the default `wakeup` delivery, unbounded
 * unless `maxConsecutiveWakes` caps it per owner. A notice carries the job's
 * output and result when it fits `inlineOutputBytes`, and `job_output`
 * withdraws a notice still pending.
 * @module @deepseek-ai/dsh-tool-jobs
 */

import type { Context } from '@deepseek-ai/cordis'
import z from '@deepseek-ai/schemastery'
import type { ContextFormed, ContentBlock } from '@deepseek-ai/dsh-llm'
import { TextRetainer } from '@deepseek-ai/dsh-output-retention'
import { defineTool, ToolArgsError } from '@deepseek-ai/dsh-tools'
import type { GenericCallView, ToolDefinition, ToolExecution } from '@deepseek-ai/dsh-tools'
import type { JobId } from '@deepseek-ai/dsh-jobs'
import type {} from '@deepseek-ai/dsh-agent'
import { createJobDelivery } from './delivery.ts'
import { publicJob, statusLine } from './render.ts'
import type { PublicJobSnapshot } from './render.ts'
import { brandString } from '@deepseek-ai/dsh-brand'

declare module '@deepseek-ai/dsh-llm' {
  interface MessageSourceMap {
    'tool-jobs': { kind: 'tool-jobs' } & ContextFormed
  }
}

/** Model-facing controller for the visible job registry. */
export const name = 'tool-jobs'
export const inject = ['tools', 'jobs', 'systemPrompt']

/**
 * How an uncollected completion reaches an owner that is already idle: `wakeup`
 * opens a turn for it, `quiet` leaves it pending until something else wakes the
 * owner. A busy owner is injected either way.
 */
export type CompletionDelivery = 'quiet' | 'wakeup'

/** Configures bounded `job_output` waits and completion-notice delivery. */
export interface Config {
  /** Wait duration applied when `job_output` sets `wait` without `timeout_ms` (default 30s). */
  waitTimeoutMs?: number
  /** Hard cap on any single wait; a larger model-supplied `timeout_ms` is clamped down to it (default 10min). */
  maxWaitTimeoutMs?: number
  /** Whether a completion opens a turn on an idle owner (default `wakeup`). */
  completionDelivery?: CompletionDelivery
  /**
   * Turns one owner may have opened by completion wakes before the next
   * notice degrades to injection, reset by any user-authored input. Absent by
   * default: every idle completion wakes its owner. Set it to bound the
   * self-exciting chain where a woken turn starts the job whose completion
   * wakes it again, at the cost of notices past the cap waiting silently for
   * the next user input.
   */
  maxConsecutiveWakes?: number
  /**
   * Largest complete completion notice, in UTF-8 bytes, that carries the
   * job's output and final result inline (default 2048); a larger one, or one
   * over the producer's `outputLimitBytes`, leaves them for `job_output`. 0
   * never inlines.
   */
  inlineOutputBytes?: number
}

export const Config: z<Config> = z.object({
  waitTimeoutMs: z.number().min(1).default(30_000),
  maxWaitTimeoutMs: z.number().min(1).default(600_000),
  completionDelivery: z.union(['quiet', 'wakeup'] as const).default('wakeup'),
  maxConsecutiveWakes: z.number().min(1),
  inlineOutputBytes: z.natural().default(2048),
})

/** Shared schema for job-control outputs. */
const PUBLIC_JOB_SCHEMA = {
  type: 'object',
  additionalProperties: false,
  properties: {
    id: { type: 'string', required: true },
    kind: { type: 'string', required: true },
    label: { type: 'string', required: true },
    status: {
      type: 'string',
      required: true,
      enum: ['running', 'stopping', 'completed', 'killed', 'failed'],
    },
    detail: { type: 'string' },
    startedAt: { type: 'integer', required: true },
    finishedAt: { type: 'integer' },
  },
} as const

const encoder = new TextEncoder()

function retainTail(text: string, maxBytes: number): string {
  const retainer = new TextRetainer({ kind: 'tail', maxBytes })
  retainer.push(text)
  return retainer.finish().text
}

function fitWithSuffix(
  content: string,
  suffix: string,
  maxBytes: number | undefined,
  omitted: string,
): string {
  const complete = `${content}${suffix}`
  if (maxBytes === undefined || encoder.encode(complete).byteLength <= maxBytes) return complete
  const fixed = `${content.endsWith(omitted.trimStart()) ? '' : omitted}${suffix}`
  const fixedBytes = encoder.encode(fixed).byteLength
  if (fixedBytes >= maxBytes) return retainTail(fixed, maxBytes)
  return `${retainTail(content, maxBytes - fixedBytes)}${fixed}`
}

function rawSingleText(content: readonly ContentBlock[]): string | undefined {
  if (content.length !== 1) return undefined
  const block = content[0]
  if (block?.type !== 'text') return undefined
  return block.text
}

function boundSingleText(content: readonly ContentBlock[], maxBytes: number): ContentBlock[] | undefined {
  const text = rawSingleText(content)
  if (text === undefined) return undefined
  return [{
    type: 'text',
    text: fitWithSuffix(text, '', maxBytes, '\n[result truncated]'),
  }]
}

/** The producer's cap for the job a `job_output` or `job_kill` call names, when it is visible to the caller. */
function visibleOutputLimit(ctx: Context, exec: ToolExecution): number | undefined {
  if (exec.name !== 'job_output' && exec.name !== 'job_kill') return undefined
  const jobId = (exec.arguments as { job_id?: unknown } | null | undefined)?.job_id
  if (typeof jobId !== 'string' || jobId.length === 0) return undefined
  return ctx.jobs.list(exec.agent?.id).find(job => job.id === jobId)?.outputLimitBytes
}

/** Validate the non-empty constraint that ParameterSchemaSpec cannot express. */
function validateJobId(value: string): JobId {
  if (value.length === 0) {
    throw new ToolArgsError([`invalid job_id: expected a non-empty string, got ${JSON.stringify(value)}`])
  }
  return brandString<JobId>(value)
}

/** Pending presentation shared by the three generic job controls. */
function presentJobCall(title: string, kind: 'read' | 'execute', rawInput?: string): GenericCallView {
  return { card: 'generic', title, kind, ...rawInput !== undefined ? { rawInput } : {} }
}

/**
 * Register job controls and deliver uncollected completions to the owner.
 * @param ctx - Controller installation context.
 * @param config - Wait limits and notification settings.
 */
export function apply(ctx: Context, config: Config): void {
  const waitDefault = config.waitTimeoutMs ?? 30_000
  const waitCap = config.maxWaitTimeoutMs ?? 600_000
  const delivery = config.completionDelivery ?? 'wakeup'
  const wakeBudget = config.maxConsecutiveWakes
  const inlineBytes = config.inlineOutputBytes ?? 2048

  if (waitDefault > waitCap) {
    throw new Error(`tool-jobs: waitTimeoutMs (${waitDefault}) exceeds maxWaitTimeoutMs (${waitCap})`)
  }
  // A budget is a count of turns: a fraction never names a turn, and
  // `Infinity` would spell an "unbounded" that omitting the field already means.
  if (wakeBudget !== undefined && !Number.isSafeInteger(wakeBudget)) {
    throw new Error(`tool-jobs: maxConsecutiveWakes (${wakeBudget}) must be a whole number of turns`)
  }

  const notices = createJobDelivery(ctx, delivery, wakeBudget, inlineBytes)

  const outputLimits = new WeakMap<ToolExecution, number>()
  ctx.on('tools/pre-execute', (exec, next) => {
    const maxBytes = visibleOutputLimit(ctx, exec)
    if (maxBytes !== undefined) outputLimits.set(exec, maxBytes)
    return next()
  }, { prepend: true })
  const finalizeJobContent: NonNullable<ToolDefinition['finalizeContent']> = (exec, result) => {
    const maxBytes = outputLimits.get(exec) ?? visibleOutputLimit(ctx, exec)
    outputLimits.delete(exec)
    if (maxBytes === undefined) return undefined
    if (exec.name === 'job_output' && !result.isError) {
      // This definition owns and schema-validates the canonical value. Preserve
      // its output/status split only while policy left the default rendering intact.
      const value = result.value as unknown as { text: string; job: PublicJobSnapshot }
      const body = value.text.length > 0 ? value.text : '(no new output)'
      const content = body.endsWith('\n') ? body.slice(0, -1) : body
      const suffix = `\n${statusLine(value.job)}`
      if (rawSingleText(result.content) === `${content}${suffix}`) {
        return [{
          type: 'text',
          text: fitWithSuffix(content, suffix, maxBytes, '\n[output truncated]'),
        }]
      }
    }
    return boundSingleText(result.content, maxBytes)
  }

  // Producers may start work only while a controller is attached.
  ctx.jobs.attachController('tool-jobs')

  // Cross-call guidance follows the filesystem sections and precedes product sections.
  ctx.systemPrompt.section({
    name: 'tool:jobs',
    order: ctx.systemPrompt.getSectionOrder('TOOL_JOBS'),
    text: 'Track every background job id you start. You are notified in-session when a job finishes — do not busy-poll or sleep on one; keep working on independent steps and do not duplicate a running job\'s work. Before giving a final answer, collect every still-relevant job with job_output (set wait: true only when you are genuinely blocked on it), and job_kill jobs that stopped mattering.',
    retirement: 'The background-job tools are no longer available. Their guidance no longer applies.',
  })

  ctx.jobs.events.subscribe({ owners: 'scope' }, notices.onEvent)

  ctx.tools.register(defineTool({
    name: 'job_output',
    discovery: {
      summary: 'Read output or wait for a result by job ID. A timeout leaves the job running.',
      action: ['查看', '读取输出', '获取', '等待', 'get', 'wait'],
      object: ['作业', '后台任务', '后台', 'job'],
      outcome: ['输出', '日志', '结果', 'output', 'logs', 'result'],
      task: {
        requires: 'A job owned by this Agent. Set wait=true to wait for completion.',
        inputs: { job_id: 'jobs:owned-id' },
        result: 'Stream reads advance the output cursor. Final results are available after completion.',
      },
    },
    description: 'Read a background job: output since the previous read for stream jobs, or the result of a finished final-output job.',
    // A timed-out wait returns job state rather than a TOOL_TIMEOUT error, so
    // this tool owns its deadline instead of using ToolDefinition.timeoutMs.
    parameters: {
      job_id: { type: 'string', required: true, description: 'Job id returned by the tool that started the background work.' },
      wait: { type: 'boolean', description: 'Block until the job finishes or the timeout expires; a timed-out wait leaves the job running. Defaults to false.' },
      timeout_ms: { type: 'number', description: 'Max wait in milliseconds with wait: true. Defaults to and is capped by configuration.' },
    },
    finalizeContent: finalizeJobContent,
    output: {
      schema: {
        type: 'object',
        additionalProperties: false,
        properties: {
          text: { type: 'string', required: true },
          job: { ...PUBLIC_JOB_SCHEMA, required: true },
        },
      },
      render: (_args, value) => {
        const body = value.text.length > 0 ? value.text : '(no new output)'
        const separator = body.endsWith('\n') ? '' : '\n'
        return [{ type: 'text', text: `${body}${separator}${statusLine(value.job)}` }]
      },
    },
    async execute(args, exec) {
      const id = validateJobId(args.job_id)
      if (args.timeout_ms !== undefined && (!Number.isFinite(args.timeout_ms) || args.timeout_ms <= 0)) {
        throw new ToolArgsError([`invalid timeout_ms: expected a positive number of milliseconds, got ${JSON.stringify(args.timeout_ms)}`])
      }
      const jobs = ctx.jobs
      const agent = exec.agent
      // A wait this execution ends on next-step input claims the read that
      // follows it: the claim stays open until that read commits, so a
      // settlement landing first is delivered by the result, not a notice.
      // The registry keeps its own abort semantics; this tool's input
      // controller only ends the wait early, and the catch below reads the
      // reason from the caller's signals.
      let endReleasedRead: (() => void) | undefined
      let releasedBy: string | undefined
      try {
        if (args.wait === true) {
          const input = new AbortController()
          // FIXME: this treats an inbox insertion whose source is `user` as a
          // user steer, but the source only says who authored the message: hooks,
          // subagents, and future hosts also deliver current-step input, and a
          // plugin may label its own context as `user`. The decision to stop
          // waiting belongs to the operation that delivered the input, not to
          // this consumer; a shared steer signal (a broadcast or AbortSignal
          // raised by the user-input entry points) should let waiters subscribe
          // and decide locally instead. Tracked in #5965.
          const checkInput = (): void => {
            // Only a user-authored message releases the wait. Other current-step
            // inputs — completion notices and injected context — stay queued for
            // the next step instead of interrupting a wait the user did not.
            if (agent === undefined || !agent.inbox.nextStep.some(message => message.source.kind === 'user')) return
            if (endReleasedRead === undefined) {
              endReleasedRead = notices.beginReleasedRead(id)
              releasedBy = 'user steered'
            }
            input.abort()
          }
          // Subscribe before reading pending input; each parallel wait owns its
          // listener. The notification follows the durable insertion commit.
          // FIXME: only this wait stops on the signal. Other blocking waits
          // (`wait_agent`, future subagent waits) keep waiting for the same
          // input and need the shared steer signal rather than their own copy of
          // this release logic. Tracked in #5965.
          const unsubscribe = agent === undefined ? () => {} : ctx.on('agent/inbox/inserted', ({ agent: subject }) => {
            if (subject === agent) checkInput()
          })
          try {
            checkInput()
            await jobs.wait(id, Math.min(args.timeout_ms ?? waitDefault, waitCap), agent?.id, AbortSignal.any([exec.signal, input.signal]))
          } catch (error) {
            // The registry reports every abort as a cancellation. A wait this
            // tool released with its own input controller ends the same way,
            // so the abort reason is read from the caller's own signal here.
            if (!input.signal.aborted) throw error
            // An input released this wait, so the read below carries the
            // current state; a cancellation leaves no consumer for that read,
            // and the claim's release delivers the settlement it withheld.
            if (exec.signal.aborted) {
              const aborted = new Error('wait aborted')
              aborted.name = 'AbortError'
              throw aborted
            }
          } finally {
            unsubscribe()
          }
        }
        const body = notices.collect(jobs.read(id, exec.agent?.id))
        // The result, not the schema, explains an interruption: the model sees
        // why a running job came back early beside its unchanged progress line.
        if (releasedBy !== undefined && (body.job.status === 'running' || body.job.status === 'stopping')) {
          body.job.detail = body.job.detail === undefined ? releasedBy : `${body.job.detail}; ${releasedBy}`
        }
        return body
      } finally {
        endReleasedRead?.()
      }
    },
    presentCall: args => presentJobCall(`Read output from background job ${args.job_id}`, 'read', args.job_id),
  }), 'tool-jobs:tool:job_output')

  ctx.tools.register(defineTool({
    name: 'job_list',
    discovery: {
      summary: 'List your running and finished background jobs with IDs and status.',
      action: ['列出', '查询', 'list', 'show'],
      object: ['后台', '作业', '后台任务', 'jobs', 'background'],
      outcome: ['列表', '状态', '编号', '运行中', '在跑', 'statuses', 'ids'],
      task: {
        result: 'A snapshot of owned jobs and their states. Output cursors stay in place.',
        provides: ['jobs:owned-id', 'jobs:status'],
      },
    },
    description: 'List your background jobs (running and finished) with their ids, kinds, and statuses.',
    parameters: {},
    // Listing reads a status snapshot and consumes no output cursor or completion notice.
    isConcurrencySafe: () => true,
    output: {
      schema: { type: 'array', items: PUBLIC_JOB_SCHEMA },
      render: (_args, jobs) => [{
        type: 'text',
        text: jobs.length === 0
          ? '(no background jobs)'
          : jobs.map(t => `${t.id} [${t.kind}] ${t.status} — ${t.label}`).join('\n'),
      }],
    },
    execute(_args, exec) {
      const jobs = ctx.jobs.list(exec.agent?.id)
      return Promise.resolve(jobs.map(publicJob))
    },
    presentCall: () => presentJobCall('List background jobs', 'read'),
  }), 'tool-jobs:tool:job_list')

  ctx.tools.register(defineTool({
    name: 'job_kill',
    discovery: {
      summary: 'Request cancellation of a running background job by ID. Check status to confirm it stopped.',
      action: ['取消作业', '取消后台', '停止', '终止', 'cancel', 'kill', 'stop'],
      object: ['作业', '后台任务', 'job'],
      outcome: ['取消请求', 'cancellation'],
      task: {
        requires: 'An owned job and intent to stop it.',
        inputs: { job_id: 'jobs:owned-id' },
        result: 'Cancellation requested or already finished. Confirm terminal status before reporting completion.',
        verify: 'jobs:status',
      },
    },
    description: 'Request cancellation of a running background job.',
    parameters: {
      job_id: { type: 'string', required: true, description: 'Job id returned by the tool that started the background work.' },
      reason: { type: 'string', description: 'Optional short reason, recorded in the log and forwarded to the job.' },
    },
    finalizeContent: finalizeJobContent,
    output: {
      schema: {
        type: 'object',
        additionalProperties: false,
        properties: {
          outcome: {
            type: 'string',
            required: true,
            enum: ['cancellation-requested', 'already-finished'],
          },
          job: { ...PUBLIC_JOB_SCHEMA, required: true },
        },
      },
      render: (_args, value) => [{
        type: 'text',
        text: value.outcome === 'already-finished'
          ? `job ${value.job.id} had already finished ${statusLine(value.job)}`
          : `requested cancellation of job ${value.job.id}`,
      }],
    },
    execute(args, exec) {
      const id = validateJobId(args.job_id)
      const jobs = ctx.jobs
      const result = jobs.kill(id, exec.agent?.id, args.reason)
      // The model's own kill is its delivery: the settlement notice would only
      // repeat what this tool result already said.
      if (result === 'requested') notices.acknowledgeKill(id)
      // A projection describes current state without consuming pending output.
      const job = publicJob(jobs.get(id, exec.agent?.id))
      return Promise.resolve({
        outcome: result === 'already-finished' ? 'already-finished' as const : 'cancellation-requested' as const,
        job,
      })
    },
    presentCall: args => presentJobCall(`Kill background job ${args.job_id}`, 'execute', args.job_id),
  }), 'tool-jobs:tool:job_kill')
}
