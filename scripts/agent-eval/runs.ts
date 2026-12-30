/** Isolated experiment scheduling, request limits and independent grading. */
import { randomUUID } from 'node:crypto'
import { z } from 'zod'
import { comparisonBytes, LiveBudgetError } from './live.ts'
import { regrade } from './report.ts'
import type { Decide, HostInput, LiveUsage, Observation, RunRow, Sample, Scenario, Variant } from './types.ts'

/** One cell in the paired comparison, including the fixture identity. */
export type Cell = Pick<RunRow, 'caseId' | 'variant' | 'sample' | 'seed' | 'management'>

// Measure only the catalog advertised on the wire, including for replay without a registry.
const catalog = z.object({
  properties: z.object({ tools: z.object({ items: z.object({ enum: z.array(z.string()) }) }) }),
})

/**
 * Rotate the execution order while preserving the same seed and sample across variants.
 * @param cases - Selected task IDs.
 * @param samples - Fixture families.
 * @param seeds - Synthetic data seeds.
 * @param variants - Requested profile settings.
 * @returns Cells in sequential execution order.
 */
export function schedule(cases: string[], samples: Sample[], seeds: number[], variants: Variant[]): Cell[] {
  const cells: Cell[] = []
  let block = 0
  for (const sample of samples) {
    for (const caseId of cases) {
      for (const seed of seeds) {
        const start = block++ % variants.length
        for (const variant of [...variants.slice(start), ...variants.slice(0, start)]) {
          cells.push({ caseId, sample, seed, variant })
        }
      }
    }
  }
  return cells
}

/**
 * Bound each task including all user turns and retry attempts.
 * @param scenario - Workspace tasks can require six reads and six writes.
 * @returns Maximum decisions per task.
 */
export function requestLimit(scenario: Scenario): 8 | 16 {
  return scenario.work ? 16 : 8
}

/** A live model with accounting local to one task. */
export interface ModelRun {
  servedModel?: () => string | undefined
  decide: Decide
  usage: () => LiveUsage
}

/**
 * Execute one task and count every decision, including unsuccessful requests.
 * @param cell - Selected experiment.
 * @param scenario - Fixture with private verification logic.
 * @param host - Scoped profile runner that releases its resources before returning.
 * @param live - Optional online adapter with its own charge reservation.
 * @param limits - Caps on model requests and elapsed time per task.
 * @returns A terminal result, with unknown costs kept distinct from zero.
 */
export async function evaluate(
  cell: Cell, scenario: Scenario, host: (input: HostInput) => Promise<Observation>,
  live?: ModelRun,
  limits: { requests: number; timeoutMs: number } = { requests: requestLimit(scenario), timeoutMs: 180_000 },
): Promise<RunRow> {
  const row: RunRow = {
    ...cell, runId: randomUUID(), mode: live ? 'live' : 'scripted',
    status: 'error', observation: null, elapsedMs: 0, cost: live ? null : 0, reasons: [],
  }
  if (scenario.skip) return { ...row, status: 'skipped', reasons: [scenario.skip] }
  const started = performance.now()
  const controller = new AbortController()
  const timer = setTimeout(() => { controller.abort('timeout') }, limits.timeoutMs)
  const attempts: NonNullable<RunRow['attempts']> = []
  row.attempts = attempts
  let previous = new Map<string, string>()
  let decisionError: unknown
  try {
    const observation = await host({
      scenario, variant: cell.variant, management: cell.management, signal: controller.signal,
      async decide(input) {
        controller.signal.throwIfAborted()
        if (attempts.length >= limits.requests) {
          controller.abort('budget')
          throw new Error('Model request limit exceeded')
        }
        // Count repeated history on every request, including previews and recovered text.
        const visible = new Map<string, string>()
        const readCalls = new Set<string>()
        let toolTextBytes = 0
        let changedToolMessages = 0
        let priorReadVisible = false
        for (const message of input.request.messages) {
          if (message.role === 'assistant') {
            for (const block of message.content) {
              if (block.type === 'tool-call' && block.name === 'read') readCalls.add(block.id)
            }
          }
          if (message.role !== 'tool') continue
          if (!message.isError && readCalls.has(message.toolCallId)) priorReadVisible = true
          const text = message.content.flatMap(block => block.type === 'text' ? [block.text] : []).join('')
          toolTextBytes += Buffer.byteLength(text)
          const before = previous.get(message.toolCallId)
          if (before !== undefined && before !== text) changedToolMessages++
          visible.set(message.toolCallId, text)
        }
        previous = visible
        const tools = input.request.tools ?? []
        const declared = tools.map(tool => tool.name)
        const loader = tools.find(tool => tool.name === 'load_tools')
        const names = catalog.safeParse(loader?.parameters).data?.properties.tools.items.enum
        const now = performance.now()
        const attempt: (typeof attempts)[number] = {
          phase: input.phase, startMs: Math.round(now - started), elapsedMs: 0,
          toolTextBytes, inputTokens: null, outputTokens: null,
        }
        attempts.push(attempt)
        try {
          attempt.requestBytes = comparisonBytes(input.request)
          const chunks = live ? await live.decide(input) : await scenario.scripted({ ...input, variant: cell.variant })
          // A rejected budget reservation never reaches the adapter.
          attempt.declared = declared
          attempt.loadable = loader ? names?.filter(name => !declared.includes(name)) : []
          attempt.changedToolMessages = changedToolMessages
          attempt.priorReadVisible = priorReadVisible
          if (!live) return chunks
          attempt.servedModel = live.servedModel?.()
          const usage = chunks.findLast(chunk => chunk.type === 'usage')?.usage
          attempt.inputTokens = usage?.inputTokens ?? null
          attempt.outputTokens = usage?.outputTokens ?? null
          return chunks
        } catch (error) {
          decisionError = error
          controller.abort('decision')
          throw error
        } finally {
          attempt.elapsedMs = Math.round(performance.now() - now)
        }
      },
    })
    row.observation = observation
    if (!live) {
      observation.inputTokens = null
      observation.outputTokens = null
    }
    controller.signal.throwIfAborted()
    const verdict = regrade({ ...row, status: 'failed' }, scenario)
    row.status = verdict.status
    row.reasons = verdict.reasons
  } catch (error) {
    const reason: unknown = controller.signal.reason
    const cause = decisionError ?? error
    if (reason === 'timeout') {
      row.status = 'timeout'
      row.reasons = ['任务超过时间上限']
    } else if (cause instanceof LiveBudgetError) {
      row.status = 'budget'
      row.reasons = ['在线调用预算或输入上限不足']
    } else if (reason === 'budget') {
      row.status = 'budget'
      row.reasons = ['模型请求次数达到上限']
    } else {
      row.reasons = [!live && cause instanceof Error ? cause.message.slice(0, 300) : '执行异常，已停止该任务']
    }
  } finally {
    clearTimeout(timer)
    row.elapsedMs = Math.round(performance.now() - started)
    if (live) {
      const usage = live.usage()
      row.cost = usage.cost
      row.cacheReadTokens = usage.cacheReadTokens ?? null
      if (row.observation) {
        row.observation.inputTokens = usage.inputTokens
        row.observation.outputTokens = usage.outputTokens
      }
    }
  }
  return row
}
