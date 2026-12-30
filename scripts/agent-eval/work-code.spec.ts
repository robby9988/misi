/** Independent repair and evidence checks for the code tasks. */
import { describe, expect, it } from 'vitest'
import type { Observation, WorkAction } from './types.ts'
import { codeCase } from './work-code.ts'

describe('code repairs', () => {
  it.each(['W01', 'W02', 'W04', 'W05'])('%s rejects the initial state and repairs from other fixtures', (id) => {
    for (const sample of ['development', 'holdout'] as const) {
      const work = codeCase(id, sample, 0).work!
      expect(work.check(work.initial)).toBe(false)
      expect(work.initial).not.toEqual(codeCase(id, sample, 1).work!.initial)
      expect(work.initial).not.toEqual(codeCase(id, sample === 'development' ? 'holdout' : 'development', 0).work!.initial)
      const files = { ...work.initial }
      const operators = sample === 'development' ? ['+', '-'] : ['*', '+']
      for (const [index, path] of work.writable.entries()) {
        const source = work.initial[path]!
        files[path] = id === 'W02'
          ? source.replaceAll('oldRate', sample === 'development' ? 'hourlyRate3' : 'unitCost7')
          : source.replace(/return x ./u, 'return x ' + operators[index]!)
      }
      expect(work.check(files)).toBe(true)
      expect(codeCase(id, sample, 1).work!.check(files)).toBe(false)
      for (const path of work.writable) {
        expect(work.check({ ...files, [path]: work.initial[path]! })).toBe(false)
        expect(work.check({ ...files, [path]: files[path]! + 'throw Error()\n' })).toBe(false)
      }
      for (const path of Object.keys(files).filter(key => !work.writable.includes(key))) {
        expect(work.check({ ...files, [path]: '// skipped\n' })).toBe(false)
      }
    }
  })

  it('requires the dependency read before the first write', () => {
    const scenario = codeCase('W02', 'development', 0)
    const result = evidence(['cost.ts', 'rates.ts'])
    expect(scenario.grade(result).pass).toBe(true)
    result.work!.actions[1]!.error = true
    expect(scenario.grade(result).pass).toBe(false)
    result.work!.actions[1]!.error = false
    result.work!.actions[1]!.seq = 9
    expect(scenario.grade(result).pass).toBe(false)
  })

  it('requires a failing check before editing the tested function', () => {
    const scenario = codeCase('W04', 'development', 0)
    const result = evidence(['charge.ts', 'test.ts'])
    expect(scenario.grade(result).pass).toBe(false)
    result.tools.push({ name: 'work_check', error: false, seq: 3, text: 'FAIL' })
    expect(scenario.grade(result).pass).toBe(true)
    result.tools[0]!.seq = 5
    expect(scenario.grade(result).pass).toBe(false)
  })
})

function evidence(paths: string[]): Observation {
  const actions: WorkAction[] = paths.map((path, index) => ({
    name: 'read', args: JSON.stringify({ file_path: path }), phase: 0, error: false, seq: index + 1,
  }))
  actions.push({ name: 'work_write', args: '{}', phase: 0, error: false, seq: 4 })
  return {
    work: { snapshots: [], actions, resumed: false, overlap: false },
    answers: [], changes: [], requests: 0, tools: [], sessionId: 'test', inputTokens: null, outputTokens: null,
  }
}
