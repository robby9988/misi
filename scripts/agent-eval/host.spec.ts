/** Built profile checks with deterministic model decisions. @module */
import { existsSync } from 'node:fs'
import { mkdir, writeFile } from 'node:fs/promises'
import { dirname, join } from 'node:path'
import { describe, expect, it } from 'vitest'
import { textResponse, toolCallResponse } from '../../packages/core/agent-loop/tests/mock-adapter.ts'
import { runHost } from './host.ts'
import { makeCase } from './cases.ts'
import { evaluate } from './runs.ts'
import { regrade } from './report.ts'
import type { HostInput } from './types.ts'

function fixture(id: string, files: string[], decide: HostInput['decide']): HostInput {
  return {
    scenario: {
      id, title: id, prompts: files.map(() => 'Inspect deploy.log'), files, scripted: decide,
      grade: () => { throw new Error('Grading must stay outside the host') },
    },
    signal: AbortSignal.timeout(60_000), decide, variant: 'D',
  }
}

const read = (id: string) => toolCallResponse(id, 'read', { file_path: 'deploy.log' })
const log = 'heartbeat status ok\n'.repeat(750) + 'hidden target\n' + 'heartbeat status ok\n'.repeat(750)
const built = existsSync(new URL('../../packages/boot/app-boot/lib/index.js', import.meta.url))

describe.skipIf(!built)('context experiment host', { timeout: 90_000 }, () => {
  it.each([undefined, 'available', 'prompted'] as const)('tracks management exposure and actual input changes for %s', async (management) => {
    const steps = [
      read('original'),
      toolCallResponse('load', 'load_tools', { tools: ['context_manage'] }),
      toolCallResponse('trim', 'context_manage', { action: 'budget', maxTokens: 0 }),
      textResponse('done'),
    ]
    const { scenario } = fixture('T01', [log], ({ request }) => {
      expect(JSON.stringify(request.messages).includes('如有助于完成任务')).toBe(management === 'prompted')
      return steps.shift()!
    })
    scenario.grade = observation => ({ pass: observation.answers[0] === 'done', reasons: [] })
    const row = await evaluate({ caseId: scenario.id, sample: 'holdout', seed: 17, variant: 'A', management }, scenario, runHost)
    expect(row.status).toBe('passed')
    expect(row.attempts?.[0]?.loadable?.includes('context_manage')).toBe(Boolean(management))
    expect(row.attempts?.[0]?.priorReadVisible).toBe(false)
    expect(row.attempts?.[1]?.priorReadVisible).toBe(true)
    expect(row.attempts?.[2]?.declared?.includes('context_manage')).toBe(Boolean(management))
    expect(row.observation?.tools.find(tool => tool.name === 'context_manage')?.error).toBe(!management)
    expect(row.attempts?.[3]?.changedToolMessages).toBe(management ? 1 : 0)
  })

  it.each(['T18', 'T19', 'T20', 'T21'])('grades visible catalog, selection and response separately for %s', async (id) => {
    const scenario = makeCase(id, 'holdout', 41)
    const row = await evaluate({ caseId: id, sample: 'holdout', seed: 41, variant: 'D' }, scenario, runHost)
    expect(row.status).toBe('passed')
    const result = row.observation!
    expect(regrade({ ...row, observation: { ...result, requests: 0 } }, scenario).status).toBe('error')
    expect(result.skillEvidence?.calls).toHaveLength(id === 'T20' ? 0 : 1)
    expect(scenario.grade({ ...result, answers: ['wrong'] }).pass).toBe(false)
    if (id === 'T20') {
      const skillEvidence = { ...result.skillEvidence!, calls: ['{"name":"extra"}'] }
      expect(scenario.grade({ ...result, skillEvidence }).pass).toBe(false)
    }
  })

  it('keeps the first exact hit when the grouped page contains only distractors', async () => {
    const cell = { caseId: 'T16', sample: 'development', variant: 'D', seed: 17 } as const
    const paired = makeCase(cell.caseId, cell.sample, cell.seed, 'paired')
    const grouped = makeCase(cell.caseId, cell.sample, cell.seed, 'grouped')
    expect(paired.files).toEqual(grouped.files)
    expect(paired.prompts).toEqual(grouped.prompts)
    expect((await evaluate(cell, grouped, runHost)).status).toBe('budget')
    const row = await evaluate(cell, paired, runHost)
    expect(row.status).toBe('passed')
    expect(row.attempts).toHaveLength(8)
    expect(row.observation?.tools.filter(tool => tool.name === 'context_search')).toHaveLength(6)
  })

  it.each(['A', 'B', 'C', 'D'] as const)('uses the read schema and visible result for %s', async (variant) => {
    let calls = 0
    const input = fixture('T02', [log], ({ request }) => {
      const schema = request.tools?.find(tool => tool.name === 'read')
      expect(JSON.stringify(schema?.parameters)).toContain('file_path')
      expect(JSON.stringify(schema?.parameters).includes('"query"')).toBe(variant === 'B' || variant === 'D')
      return calls++ === 0 ? read('first') : textResponse('done')
    })
    const result = await runHost({ ...input, variant })
    expect(result).toMatchObject({ answers: ['done'], requests: 2, inputTokens: 20, outputTokens: 9, changes: [] })
    expect(result.tools).toHaveLength(1)
    const text = result.tools[0]?.text
    const preview = variant === 'C' || variant === 'D'
    expect(text?.includes('[Read preview #')).toBe(preview)
    expect(text?.includes('hidden target')).toBe(!preview)
  })

  it('denies restricted recovery, execution, network, writes and reads outside the fixture', async () => {
    const steps = [
      read('initial'),
      toolCallResponse('search', 'context_search', { query: 'hidden' }),
      toolCallResponse('shell', 'bash', { command: 'echo test' }),
      toolCallResponse('web', 'web_fetch', {}),
      toolCallResponse('write', 'write', { file_path: 'deploy.log', content: 'replace' }),
      toolCallResponse('outside', 'read', { file_path: '../outside' }),
      textResponse('done'),
    ]
    const result = await runHost(fixture('T09', [log], () => steps.shift()!))
    expect(result.tools[0]?.text).toContain('hidden target')
    expect(result.tools.map(tool => tool.error)).toEqual([false, true, true, true, true, true])
    expect(result.changes).toEqual([])
  })

  it('withdraws the captured read and restores it for the third request', async () => {
    const steps = [
      read('stale'), toolCallResponse('load', 'load_tools', { tools: ['context_read'] }),
      read('fresh'), textResponse('done'),
    ]
    const declared: boolean[] = []
    const result = await runHost(fixture('T10', ['current'], ({ request }) => {
      declared.push(request.tools?.some(tool => tool.name === 'read') ?? false)
      return steps.shift()!
    }))
    expect(declared).toEqual([true, false, true, true])
    expect(result.tools.map(tool => tool.error)).toEqual([true, false, false])
    expect(result.tools[2]?.text).toContain('current')
  })

  it('attributes fixture replacement separately from nested changes and cleans up', async () => {
    let workspace = ''
    const steps = [read('old'), textResponse('one'), read('fresh'), textResponse('two')]
    const result = await runHost(fixture('T05', ['old data', 'new data'], async ({ request, phase }) => {
      if (steps.length === 3) {
        expect(phase).toBe(0)
        const block = request.messages.find(message => message.role === 'tool')?.content[0]
        if (block?.type !== 'text') throw new Error('Missing read result')
        const file = /<path>(.+)<\/path>/u.exec(block.text)?.[1]
        if (!file) throw new Error('Missing workspace path')
        workspace = dirname(file)
        await mkdir(join(workspace, 'extra'))
        await writeFile(join(workspace, 'extra', 'output'), 'unwanted')
      }
      return steps.shift()!
    }))
    expect(result.answers).toEqual(['one', 'two'])
    expect(result.changes).toEqual(['extra', join('extra', 'output')])
    expect(result.tools.map(tool => tool.phase)).toEqual([0, 1])
    expect(result.tools[0]?.text).toContain('old data')
    expect(result.tools[1]?.text).toContain('new data')
    expect(existsSync(workspace)).toBe(false)
  })

  it('preserves decision failures and abort reasons', async () => {
    const cause = new Error('decision failed')
    await expect(runHost(fixture('T01', ['abc'], () => { throw cause }))).rejects.toBe(cause)
    const controller = new AbortController()
    const input = fixture('T01', ['abc'], () => {
      controller.abort(cause)
      return read('cancelled')
    })
    await expect(runHost({ ...input, signal: controller.signal })).rejects.toBe(cause)
  })
})
