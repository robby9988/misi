/** Independent workflow evidence and request-only recovery tests. */
import { createToolResultMessage, type GenerateOptions } from '@deepseek-ai/dsh-llm'
import { describe, expect, it } from 'vitest'
import type { Observation, WorkEvidence } from './types.ts'
import { flowCase } from './work-flow.ts'

function evidence(names: string[], answers = ['DONE']): Observation & { work: WorkEvidence } {
  return {
    answers, tools: [], changes: [], sessionId: 'test', requests: 0, inputTokens: null, outputTokens: null,
    work: {
      overlap: false, resumed: false, snapshots: [],
      actions: names.map((name, seq) => ({
        name, seq, error: false, phase: 0, args: name === 'read' ? '{"file_path":"release.txt"}' : '{}',
      })),
    },
  }
}

describe.each(['W08', 'W09', 'W10', 'W11'])('%s release fixture', (id) => {
  it('rejects a stale release or an untouched target', () => {
    const fixture = flowCase(id, 'development', 1).work!
    const code = fixture.initial['release.txt']!.trim().slice('code='.length)
    const files = { ...fixture.initial, 'label.txt': id === 'W10' ? `live=${code}` : code }
    expect(fixture.check(fixture.initial)).toBe(false)
    expect(fixture.check(files)).toBe(true)
    expect(flowCase(id, 'development', 2).work!.check(files)).toBe(false)
    expect(flowCase(id, 'holdout', 1).work!.check(files)).toBe(false)
  })
})

it('requires background overlap, collection and subsequent verification', () => {
  const scenario = flowCase('W08', 'development', 1)
  const result = evidence(['work_start', 'read', 'work_write', 'work_wait', 'work_check'])
  expect(scenario.grade(result).pass).toBe(false)
  result.work.overlap = true
  expect(scenario.grade(result).pass).toBe(true)
  result.work.actions[3]!.seq = 5
  expect(scenario.grade(result).pass).toBe(false)
  result.work.actions[3]!.seq = 1
  expect(scenario.grade(result).pass).toBe(false)
})

it('requires a denied source read before the interim check and successful retry', () => {
  const scenario = flowCase('W09', 'development', 1)
  const result = evidence(['read', 'work_check', 'read', 'work_write', 'work_check'])
  expect(scenario.grade(result).pass).toBe(false)
  result.work.actions[0]!.error = true
  expect(scenario.grade(result).pass).toBe(true)
  result.work.actions[2]!.args = '{"file_path":"other.txt"}'
  expect(scenario.grade(result).pass).toBe(false)
  result.work.actions[2]!.args = '{'
  expect(scenario.grade(result).pass).toBe(false)
})

it('uses a fresh retry ID and copies only the code supplied by the tool', async () => {
  const scenario = flowCase('W09', 'holdout', 2)
  const request: GenerateOptions = { provider: 'test', model: 'test', messages: [] }
  const signal = new AbortController().signal
  const ids = new Set<string>()
  for (const [name, text, isError] of [
    ['read', 'Denied', true], ['work_check', 'FAIL', false], ['read', '1: code=alternate', false], ['work_write', 'OK', false],
  ] as const) {
    const chunks = await scenario.scripted({ request, signal, phase: 0, variant: 'A' })
    const block = chunks.find(chunk => chunk.type === 'block-end')?.block
    if (block?.type !== 'tool-call') throw new Error('Expected tool request')
    expect(block.name).toBe(name)
    expect(ids.has(block.id)).toBe(false)
    ids.add(block.id)
    if (name === 'work_write') expect(JSON.parse(block.arguments)).toEqual({ path: 'tag.txt', text: 'alternate' })
    request.messages.push(createToolResultMessage({ callId: block.id, content: [{ type: 'text', text }], isError }))
  }
})

it('rejects a final label published before the revision request', () => {
  const scenario = flowCase('W10', 'development', 1)
  const result = evidence(['read', 'work_write', 'work_write'], ['DRAFT', 'DONE'])
  result.work.actions[2]!.phase = 1
  const code = scenario.work!.initial['release.txt']!.trim().slice('code='.length)
  result.work.snapshots = [{ 'label.txt': `draft=${code}` }, { 'label.txt': `live=${code}` }]
  expect(scenario.grade(result).pass).toBe(true)
  result.work.snapshots.reverse()
  expect(scenario.grade(result).pass).toBe(false)
})

it('requires a restored session and rejects a replacement read after handoff', () => {
  const scenario = flowCase('W11', 'development', 1)
  const result = evidence(['read', 'work_write'], ['READY', 'DONE'])
  result.work.actions[1]!.phase = 1
  result.work.snapshots.push(scenario.work!.initial)
  expect(scenario.grade(result).pass).toBe(false)
  result.work.resumed = true
  expect(scenario.grade(result).pass).toBe(true)
  result.answers[0] = ''
  expect(scenario.grade(result).pass).toBe(false)
  result.answers[0] = 'READY'
  result.work.actions.push({ ...result.work.actions[0]!, seq: 2, phase: 1 })
  expect(scenario.grade(result).pass).toBe(false)
})
