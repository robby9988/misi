/** Local matrix scheduling, cancellation, cost containment and durable record checks. */
import { mkdtempSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { createToolResultMessage, ToolCallId } from '@deepseek-ai/dsh-llm'
import { describe, expect, it } from 'vitest'
import { LiveBudgetError } from './live.ts'
import { publish, readRun } from './records.ts'
import { evaluate, schedule, type Cell } from './runs.ts'
import type { HostInput, Observation, Scenario } from './types.ts'

const cell: Cell = { caseId: 'T02', seed: 17, sample: 'development', variant: 'A' }
const scenario: Scenario = {
  id: 'T02', title: 'test', prompts: ['read'], files: ['data'],
  scripted: () => [], grade: observation => ({ pass: observation.answers[0] === 'ok', reasons: [] }),
}
const observation: Observation = {
  answers: ['ok'], changes: [], tools: [], requests: 1, sessionId: 'one', inputTokens: null, outputTokens: null,
}

async function request(input: HostInput) {
  await input.decide({ signal: input.signal, phase: 0, request: { provider: 'test', model: 'script', messages: [], signal: input.signal } })
  return { ...observation }
}

describe('agent experiments', () => {
  it('does not count a locally rejected request as a visible declaration', async () => {
    const row = await evaluate(cell, scenario, async ({ decide, signal }) => {
      const tools = [{ name: 'context_manage', description: 'Inspect', parameters: { type: 'object' } }]
      await decide({ signal, phase: 0, request: { provider: 'test', model: 'trial', messages: [], tools } })
      return observation
    }, {
      decide: () => { throw new LiveBudgetError('limit') },
      usage: () => ({ inputTokens: 0, outputTokens: 0, cost: 0 }),
    })
    expect(row.status).toBe('budget')
    expect(row.attempts?.[0]?.declared).toBeUndefined()
    expect(row.attempts?.[0]?.loadable).toBeUndefined()
  })

  it('counts repeated tool text in UTF-8 separately from simulated token usage', async () => {
    const row = await evaluate(cell, scenario, async ({ decide, signal }) => {
      const tool = createToolResultMessage({
        callId: ToolCallId('read'), content: [{ type: 'text', text: '测🌏' }], isError: false,
      })
      for (const phase of [0, 1]) {
        await decide({ phase, signal, request: { provider: 'test', model: 'script', messages: [tool] } })
      }
      return { ...observation, requests: 2 }
    })
    expect(row.attempts?.map(item => [item.phase, item.toolTextBytes, item.inputTokens]))
      .toEqual([[0, 7, null], [1, 7, null]])
    expect(row.attempts?.[0]?.requestBytes).toBeGreaterThan(7)
    expect(row.attempts?.[1]?.requestBytes).toBe(row.attempts?.[0]?.requestBytes)
  })

  it('rotates a complete paired matrix without changing seeds', () => {
    const cells = schedule(Array.from({ length: 12 }, (_, i) => 'T' + String(i + 1)), ['development', 'holdout'], [17], ['A', 'B', 'C', 'D'])
    expect(new Set(cells.map(item => JSON.stringify(item))).size).toBe(96)
    expect(cells.slice(4, 8).map(item => item.variant)).toEqual(['B', 'C', 'D', 'A'])
    expect(cells.every(item => item.seed === 17)).toBe(true)
  })

  it('rejects unauthorized effects and counts attempted model calls even on failure', async () => {
    const changed = await evaluate(cell, scenario, async () => ({ ...observation, changes: ['extra'] }))
    expect(changed.status).toBe('failed')
    const limited = await evaluate(cell, scenario, request, undefined, { requests: 0, timeoutMs: 1000 })
    expect(limited.status).toBe('budget')
    const over = await evaluate(cell, scenario, request, {
      decide: () => { throw new LiveBudgetError('limit') },
      usage: () => ({ inputTokens: 8, outputTokens: 4, cost: 0.25 }),
    })
    expect(over).toMatchObject({ status: 'budget', cost: 0.25 })
    const unknown = await evaluate(cell, scenario, request, {
      decide: () => { throw new Error('private detail') },
      usage: () => ({ inputTokens: null, outputTokens: null, cost: null }),
    })
    expect(unknown).toMatchObject({ status: 'error', cost: null })
    expect(JSON.stringify(unknown)).not.toContain('private detail')
  })

  it('waits for host cancellation cleanup and retains the timeout', async () => {
    let cleaned = false
    const row = await evaluate(cell, scenario, async ({ signal }) => {
      await new Promise<void>((resolve) => { signal.addEventListener('abort', () => { resolve() }, { once: true }) })
      cleaned = true
      return observation
    }, undefined, { requests: 1, timeoutMs: 1 })
    expect(cleaned).toBe(true)
    expect(row.status).toBe('timeout')
  })

  it('reads complete cells only and detects a misplaced record', async () => {
    const dir = mkdtempSync(join(tmpdir(), 'agent-eval-test-'))
    try {
      const plan = { version: 1, mode: 'scripted', model: 'scripted', cells: [cell, { ...cell, variant: 'B' }],
        profile: 'profile', evaluator: 'evaluator', revision: 'revision', diff: 'diff' }
      publish(join(dir, 'plan.json'), plan)
      const row = await evaluate(cell, scenario, request)
      expect(row.status).toBe('passed')
      publish(join(dir, '0.json'), row)
      expect(() => { publish(join(dir, '0.json'), {}) }).toThrow()
      expect(readRun(dir).rows).toEqual([row])
      publish(join(dir, '1.json'), row)
      expect(() => readRun(dir)).toThrow('index 1')
      rmSync(join(dir, '0.json'))
      expect(() => readRun(dir)).toThrow('Noncontiguous')
    } finally {
      rmSync(dir, { recursive: true, force: true })
    }
  })
})
