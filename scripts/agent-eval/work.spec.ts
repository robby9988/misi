/** Built-workspace integration and offline evidence rejection. */
import { existsSync } from 'node:fs'
import { describe, expect, it } from 'vitest'
import { textResponse, toolCallResponse } from '../../packages/core/agent-loop/tests/mock-adapter.ts'
import { makeCase } from './cases.ts'
import { runHost } from './host.ts'
import { regrade } from './report.ts'
import { evaluate } from './runs.ts'

const built = existsSync(new URL('../../packages/boot/app-boot/lib/index.js', import.meta.url))

describe.skipIf(!built)('workspace benchmark', { timeout: 60_000 }, () => {
  it.each(['W06', 'W08', 'W09', 'W11'])('regrades actual workspace and tool evidence for %s', async (caseId) => {
    const scenario = makeCase(caseId, 'holdout', 41)
    const row = await evaluate({ caseId, variant: 'D', seed: 41, sample: 'holdout' }, scenario, runHost)
    expect(row.status, row.reasons.join(',')).toBe('passed')
    const observation = row.observation!
    const work = observation.work!
    if (caseId === 'W06') expect(work.actions.filter(action => action.name === 'read').length).toBeGreaterThan(1)
    if (caseId === 'W08') expect(work.overlap).toBe(true)
    if (caseId === 'W11') expect(work.resumed).toBe(true)
    if (caseId === 'W09') {
      const copy = structuredClone(row)
      const reads = copy.observation!.work!.actions.filter(action => action.name === 'read')
      reads[1]!.callId = reads[0]!.callId
      expect(regrade(copy, scenario).status).toBe('failed')
    }
    const edited = structuredClone(row)
    edited.observation!.work!.snapshots.at(-1)!['extra.txt'] = 'unexpected'
    expect(regrade(edited, scenario).status).toBe('failed')
    const hidden = structuredClone(row)
    delete hidden.observation!.tools.at(-1)!.text
    expect(regrade(hidden, scenario).status).toBe('failed')
    observation.changes.push('extra.txt')
    expect(regrade(row, scenario).status).toBe('failed')
  })

  it('rejects attempted writes outside the task and a bare completion claim', async () => {
    const scenario = makeCase('W02', 'development', 17)
    const decisions = [toolCallResponse('bad', 'work_write', { path: '../outside.txt', text: 'x' }), textResponse('DONE')]
    const observation = await runHost({
      scenario, variant: 'D', signal: AbortSignal.timeout(30_000), decide: () => decisions.shift()!,
    })
    expect(observation.tools[0]?.error).toBe(true)
    expect(observation.changes).toEqual([])
    expect(scenario.grade(observation).reasons).toContain('goal-missed')
  })
})
