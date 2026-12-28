/** Completion text and inline delivery limits for background jobs. */

import { boundContextSummary, createUserMessage } from '@deepseek-ai/dsh-llm/message'
import { TextRetainer } from '@deepseek-ai/dsh-output-retention'
import type { JobView } from '@deepseek-ai/dsh-jobs'
import { publicJob, statusLine } from './render.ts'

const encoder = new TextEncoder()

function retainHead(text: string, maxBytes: number): string {
  const retainer = new TextRetainer({ kind: 'head', maxBytes })
  retainer.push(text)
  return retainer.finish().text
}

/**
 * One-line account of a settled job for the `notice` form's collapsed row.
 * @param job - the settled job.
 * @returns its kind, label, and status, bounded like every notice summary.
 */
function completionSummary(job: JobView): string {
  return boundContextSummary(`${job.kind} ${job.label} ${statusLine(publicJob(job))}`)
}

/**
 * The job's label as a notice names it: the first non-empty line, bounded
 * like a notice summary. The model wrote the full command and holds the job id.
 * @param job - the settled job.
 * @returns ` (kind: label) finished [status: …]`.
 */
function noticeDetail(job: JobView): string {
  const text = job.label.trimStart()
  const newline = text.indexOf('\n')
  const label = boundContextSummary(newline === -1 ? text : `${text.slice(0, newline)}…`)
  return ` (${job.kind}: ${label}) finished ${statusLine(publicJob(job))}`
}

/**
 * The notice that carries the job's output and final result, when the
 * complete text fits both `maxBytes` and the producer's cap.
 * @param job - the settled job.
 * @param output - the consuming read taken at settlement.
 * @param maxBytes - the configured inline bound.
 * @returns the notice text, or undefined when it does not fit.
 */
function inlineCompletionNotice(job: JobView, output: string, maxBytes: number): string | undefined {
  const head = `background job ${job.id}${noticeDetail(job)}`
  const text = output.length === 0 ? `${head}. No new output.` : `${head}. Output:\n${output.replace(/\n$/, '')}`
  const bytes = encoder.encode(text).byteLength
  return bytes <= maxBytes && bytes <= (job.outputLimitBytes ?? Infinity) ? text : undefined
}

function fitCompletionNotice(job: JobView): string {
  const prefix = `background job ${job.id}`
  const detail = noticeDetail(job)
  const action = '\nDone; job_output.'
  const complete = `${prefix}${detail}. Read its output with job_output.`
  const maxBytes = job.outputLimitBytes
  if (maxBytes === undefined || encoder.encode(complete).byteLength <= maxBytes) return complete
  const omitted = '\n[notice truncated]'
  const fixed = `${prefix}${omitted}${action}`
  const fixedBytes = encoder.encode(fixed).byteLength
  if (fixedBytes <= maxBytes) {
    return fixedBytes === maxBytes
      ? fixed
      : `${prefix}${retainHead(detail, maxBytes - fixedBytes)}${omitted}${action}`
  }
  const compact = `${prefix}${action}`
  const compactBytes = encoder.encode(compact).byteLength
  if (compactBytes <= maxBytes) return compact
  // A partial UUID cannot identify the job. Point the model at the listing instead.
  const recovery = 'background job ended; use job_list for id.'
  if (encoder.encode(recovery).byteLength <= maxBytes) return recovery
  return retainHead('job_list', maxBytes)
}

/**
 * Build one completion message and identify whether it carries the consuming read.
 * @param job - Terminal job snapshot.
 * @param held - Output read at settlement, when available.
 * @param inlineBytes - Configured notice size limit.
 * @returns Message for the owner and its output delivery mode.
 */
export function completionNotice(job: JobView, held: string | undefined, inlineBytes: number): {
  message: ReturnType<typeof createUserMessage>
  inline: boolean
} {
  const inline = held === undefined ? undefined : inlineCompletionNotice(job, held, inlineBytes)
  const message = createUserMessage({
    content: [{
      type: 'text',
      text: inline ?? fitCompletionNotice(job),
    }],
    source: {
      kind: 'tool-jobs',
      form: 'notice',
      summary: completionSummary(job),
    },
  })
  return { message, inline: inline !== undefined }
}
