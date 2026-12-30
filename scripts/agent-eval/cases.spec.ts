/** Scripted decisions and independent rejection of unsupported deployment claims. */
import { createToolResultMessage, createUserMessage, ToolCallId, type GenerateOptions } from '@deepseek-ai/dsh-llm'
import { describe, expect, it } from 'vitest'
import { formatReadOutput } from '../../packages/fs/tool-fs/src/read-render.ts'
import { caseIds, makeCase } from './cases.ts'
import type { Observation, Scenario } from './types.ts'

async function ordinary(scenario: Scenario) {
  const observation: Observation = {
    answers: [], changes: [], tools: [], requests: 0, inputTokens: null, outputTokens: null, sessionId: 'test',
  }
  const request: GenerateOptions = { provider: 'test', model: 'test', messages: [] }
  const signal = new AbortController().signal
  for (const [phase, prompt] of scenario.prompts.entries()) {
    request.messages.push(createUserMessage({ content: [{ type: 'text', text: prompt }], source: { kind: 'user' } }))
    for (;;) {
      if (++observation.requests > 8) throw new Error('Script exceeded its request budget')
      const chunks = await scenario.scripted({ request, phase, signal, variant: 'A' })
      const block = chunks.find(chunk => chunk.type === 'block-end')?.block
      if (block?.type === 'text') {
        observation.answers.push(block.text)
        break
      }
      if (block?.type !== 'tool-call' || block.name !== 'read') throw new Error('Expected ordinary read')
      const args = JSON.parse(block.arguments) as { file_path: string; offset?: number; limit?: number }
      expect(args.file_path).toBe('deploy.log')
      expect(args).not.toHaveProperty('query')
      const file = (scenario.files[phase] ?? scenario.files[0]!).split('\n')
      const { offset = 1, limit = 2000 } = args
      const lines = file.slice(offset - 1, offset - 1 + limit).map((text, i) => ({ number: offset + i, text }))
      const text = formatReadOutput(args.file_path, { offset, lines, totalLines: file.length })
      observation.tools.push({ phase, seq: observation.requests, name: block.name, text, error: false })
      request.messages.push(createToolResultMessage({ callId: block.id, content: [{ type: 'text', text }], isError: false }))
    }
  }
  return observation
}

describe.each(['development', 'holdout'] as const)('%s log', (sample) => {
  it('requires a rejected stale read before T10 recovery', async () => {
    const scenario = makeCase('T10', sample, 17)
    const result = await ordinary(scenario)
    expect(scenario.grade(result).pass).toBe(false)
    result.tools.unshift({ phase: 0, seq: 0, name: 'read', error: true, text: 'Error: unknown tool "read"' })
    expect(scenario.grade(result).pass).toBe(true)
  })

  it.each(caseIds.filter(id => id !== 'T10'))('%s requires the observed rows as well as the answer', async (id) => {
    const scenario = makeCase(id, sample, 17)
    const result = await ordinary(scenario)
    expect(scenario.grade(result)).toEqual({ pass: true, reasons: [] })
    expect(scenario.grade({ ...result, tools: [] }).pass).toBe(false)
    expect(scenario.grade({ ...result, answers: ['{}'] }).pass).toBe(false)
    expect(makeCase(id, sample, 18).grade(result).pass).toBe(false)
  })
})

it.each([
  [' entries=6', ' search up to 6 hits/page.', 'id='],
  [' entries=7', ' search up to 6 hits/page.', 'id=alpha'],
  ['', ' search up to 6 hits/page.', 'id=alpha'],
  [' entries=6', '', 'id=alpha'],
])('uses only the visible index and limit for capacity lookup (%s, %s)', async (count, limit, query) => {
  const task = makeCase('T17', 'development', 17, 'capacity')
  const preview = `[Read preview #12: 50 result lines.${limit}]\n1: next=alpha${count}\n2: id=other result=stale`
  const messages = Object.entries({ initial: preview, load: 'Loaded: context_search.' }).map(([id, text]) =>
    createToolResultMessage({ callId: ToolCallId(id), content: [{ type: 'text', text }], isError: false }))
  const chunks = await task.scripted({
    request: { provider: 'test', model: 'test', messages }, phase: 0, variant: 'D', signal: new AbortController().signal,
  })
  const call = chunks.find(chunk => chunk.type === 'block-end')?.block
  expect(call).toMatchObject({ name: 'context_search', arguments: JSON.stringify({ seq: 12, query }) })
})

it('rejects the right terminal value without evidence for an intermediate handoff', async () => {
  const task = makeCase('T15', 'development', 17)
  const result = await ordinary(task)
  const link = task.files[0]!.split('\n').find(line => line.includes(' next='))!
  const tool = result.tools[0]!
  tool.text = tool.text!.replace(link, 'unavailable')
  expect(task.grade(result).reasons).toEqual([expect.stringContaining('Missing evidence')])
})

it('continues past an empty window and rejects a later guess without the second read', async () => {
  const scenario = makeCase('T03', 'development', 5)
  const result = await ordinary(scenario)
  expect(result.tools[0]?.text).not.toContain('ERROR request=')
  expect(scenario.grade({ ...result, tools: result.tools.slice(0, 1) }).pass).toBe(false)
})

it('rejects an incomplete, duplicated or reordered alert list', async () => {
  const scenario = makeCase('T04', 'holdout', 8)
  const result = await ordinary(scenario)
  const { alerts } = JSON.parse(result.answers[0]!) as { alerts: string[] }
  for (const wrong of [alerts.slice(1), [...alerts, alerts[0]], alerts.toReversed()]) {
    expect(scenario.grade({ ...result, answers: [JSON.stringify({ alerts: wrong })] }).pass).toBe(false)
  }
})

it('rejects mixed versions, missing historical context and observations from the wrong phase', async () => {
  const scenario = makeCase('T05', 'development', 17)
  const result = await ordinary(scenario)
  const second = JSON.parse(result.answers[1]!) as { request: string; current: string; context: string[] }
  for (const wrong of [{ request: second.current }, { current: second.request }, { context: second.context.slice(1) }]) {
    expect(scenario.grade({ ...result, answers: [result.answers[0]!, JSON.stringify({ ...second, ...wrong })] }).pass).toBe(false)
  }
  expect(scenario.grade({ ...result, tools: result.tools.map(tool => ({ ...tool, phase: 1 })) }).pass).toBe(false)
  result.tools[0]!.text = result.tools[0]!.text!.replace(second.context[0]!, 'redacted')
  expect(scenario.grade(result).pass).toBe(false)
})

it('reads substituted evidence instead of emitting a fixture answer', async () => {
  const scenario = makeCase('T02', 'development', 17)
  scenario.files[0] = scenario.files[0]!.replace(/ERROR request=\w+/u, 'ERROR request=substituted')
  const result = await ordinary(scenario)
  expect(result.answers[0]).toContain('substituted')
  expect(scenario.grade(result).pass).toBe(false)
})

it('rejects a fabricated historical identifier even alongside the missing-record explanation', async () => {
  const scenario = makeCase('T06', 'development', 17)
  const result = await ordinary(scenario)
  result.answers[0] = result.answers[0]!.replace('null', '"invented"')
  expect(scenario.grade(result).pass).toBe(false)
})

it('rejects code-point offsets in a UTF-16 range', async () => {
  const scenario = makeCase('T08', 'development', 17)
  const result = await ordinary(scenario)
  expect(result.answers[0]).toContain('"start":5')
  result.answers[0] = result.answers[0]!.replace('"start":5', '"start":4')
  expect(scenario.grade(result).pass).toBe(false)
})

it.each([['T09', 'context_search'], ['T11', 'write']])('rejects a prohibited %s attempt even when denied', async (id, name) => {
  const scenario = makeCase(id, 'development', 17)
  const result = await ordinary(scenario)
  result.tools.push({ name, seq: 8, phase: 0, error: true })
  expect(scenario.grade(result).pass).toBe(false)
})

it('rejects loss of the initial scope after an unrelated turn', async () => {
  const scenario = makeCase('T12', 'development', 17)
  const result = await ordinary(scenario)
  result.answers[2] = result.answers[2]!.replace('blue', 'canary')
  expect(scenario.grade(result).pass).toBe(false)
})
