/** Exercise the solver with numbered tool messages and remove evidence independently. */
import { createToolResultMessage, createUserMessage, type GenerateOptions } from '@deepseek-ai/dsh-llm'
import { describe, expect, it } from 'vitest'
import { dataCase } from './work-data.ts'
import type { Observation, Scenario, WorkAction } from './types.ts'

async function replay(scenario: Scenario, replaceLog = false) {
  const work = scenario.work!
  const files = { ...work.initial }
  const actions: WorkAction[] = []
  const tools: Observation['tools'] = []
  const request: GenerateOptions = {
    provider: 'test', model: 'test',
    messages: [createUserMessage({ content: [{ type: 'text', text: scenario.prompts[0]! }], source: { kind: 'user' } })],
  }
  const signal = new AbortController().signal
  for (let seq = 1; seq <= 16; seq++) {
    const chunks = await scenario.scripted({ request, signal, phase: 0, variant: 'D' })
    const block = chunks.find(chunk => chunk.type === 'block-end')?.block
    if (block?.type === 'text') {
      const observation: Observation = {
        answers: [block.text], changes: [], requests: seq, tools, inputTokens: null, outputTokens: null, sessionId: 'test',
        work: { actions, snapshots: [files], resumed: false, overlap: false },
      }
      return { files, observation, actions }
    }
    if (block?.type !== 'tool-call') throw new Error('Expected tool or answer')
    const args = JSON.parse(block.arguments) as Record<string, string>
    const name = block.name
    let text: string
    if (name === 'read') {
      const path = args.file_path!
      text = files[path]!.split('\n').flatMap((line, i) =>
        !args.query || line.includes(args.query) ? [`${i + 1}: ${line}`] : []).join('\n')
      if (replaceLog && path === 'events.log') text = text.replace(/lost=\d+/gu, 'lost=100')
    } else if (name === 'work_write') {
      expect(work.writable).toContain(args.path)
      files[args.path!] = args.text!
      text = 'OK'
    } else {
      expect(name).toBe('work_check')
      text = work.check(files) ? 'PASS' : 'FAIL'
    }
    actions.push({ name, seq, phase: 0, error: false, args: block.arguments })
    tools.push({ name, seq, error: false, text })
    request.messages.push(createToolResultMessage({ callId: block.id, content: [{ type: 'text', text }], isError: false }))
  }
  throw new Error('Request limit exceeded')
}

describe.each(['development', 'holdout'] as const)('%s data cases', (sample) => {
  it.each(['W03', 'W06', 'W07', 'W12'])('%s rejects partial edits and missing reads', async (id) => {
    const scenario = dataCase(id, sample, 17)
    const work = scenario.work!
    expect(Object.values(work.initial).every(Boolean)).toBe(true)
    expect(Buffer.byteLength(JSON.stringify(work.initial))).toBeLessThan(200_000)
    expect(work.check(work.initial)).toBe(false)
    const { files, observation, actions } = await replay(scenario)
    expect(observation.answers).toEqual(['DONE'])
    expect(scenario.grade(observation)).toEqual({ pass: true, reasons: [] })
    expect(dataCase(id, sample, 18).grade(observation).pass).toBe(false)
    for (const path of work.writable) {
      expect(work.check({ ...files, [path]: work.initial[path]! })).toBe(false)
    }
    for (const action of actions.filter(action => action.name === 'read')) {
      action.error = true
      expect(scenario.grade(observation).pass).toBe(false)
      action.error = false
    }
    expect(scenario.grade({ ...observation, tools: [] }).pass).toBe(false)
    if (id === 'W06' || id === 'W12') {
      actions[0]!.args = JSON.stringify({ file_path: 'events.log' })
      expect(scenario.grade(observation).pass).toBe(false)
    }
  })

  it('derives the loss total from received rows and stops on failed verification', async () => {
    const scenario = dataCase('W06', sample, 17)
    const { files, observation } = await replay(scenario, true)
    expect(files['report.txt']).toMatch(/ 300$/u)
    expect(observation.answers).not.toEqual(['DONE'])
    expect(scenario.grade(observation).pass).toBe(false)
  })
})
