/** Workspace cases and evidence shared by initial grading and offline rescoring. */
import { isDeepStrictEqual } from 'node:util'
import { z } from 'zod'
import { codeCase } from './work-code.ts'
import { dataCase } from './work-data.ts'
import { flowCase } from './work-flow.ts'
import type { Observation, Sample, Scenario } from './types.ts'

/** Workspace tasks use a separate namespace from the read-only experiments. */
export const workIds = ['W01', 'W02', 'W03', 'W04', 'W05', 'W06', 'W07', 'W08', 'W09', 'W10', 'W11', 'W12']

const writeArgs = z.strictObject({ path: z.string(), text: z.string().max(65_536) })

function verified(scenario: Scenario, observation: Observation): boolean {
  const { work, tools, answers, requests } = observation
  const fixture = scenario.work
  if (!work || !fixture || !requests || work.actions.length !== tools.length
    || answers.length !== scenario.prompts.length || answers.at(-1) !== 'DONE'
    || work.snapshots.length !== answers.length) return false
  if (scenario.id === 'W09') {
    const reads = work.actions.filter(action => action.name === 'read')
    if (!reads[0]?.callId || !reads[1]?.callId || reads[0].callId === reads[1].callId) return false
  }
  const files = { ...fixture.initial }
  let previous = -1
  let written = false
  let checked = false
  let index = 0
  for (const [phase, snapshot] of work.snapshots.entries()) {
    while (work.actions[index]?.phase === phase) {
      const action = work.actions[index]
      const tool = tools[index++]
      if (!action || !tool || action.seq <= previous || tool.seq !== action.seq || tool.name !== action.name
        || tool.error !== action.error || tool.phase !== phase) return false
      previous = action.seq
      if (action.name === 'work_write') {
        const edit = writeArgs.safeParse(JSON.parse(action.args))
        if (action.error || !edit.success || !fixture.writable.includes(edit.data.path)) return false
        files[edit.data.path] = edit.data.text
        written = true
        checked = false
      }
      if (action.name === 'work_check') checked = !action.error && tool.text === 'PASS' && fixture.check(files)
    }
    if (!isDeepStrictEqual(snapshot, files)) return false
  }
  return index === tools.length && written && checked && fixture.check(files)
    && tools.some(tool => tool.name === 'read' && !tool.error && tool.text)
}

/**
 * Attach file and model-visible result checks to a task-specific verifier.
 * @param id Workspace task identifier.
 * @param sample Fixture family.
 * @param seed Input seed.
 * @returns Graded scenario with private fixture checks.
 */
export function makeWorkCase(id: string, sample: Sample, seed: number): Scenario {
  const create = ['W01', 'W02', 'W04', 'W05'].includes(id) ? codeCase
    : ['W08', 'W09', 'W10', 'W11'].includes(id) ? flowCase : dataCase
  const scenario = create(id, sample, seed)
  return {
    ...scenario,
    grade(observation) {
      const finalFiles = observation.work?.snapshots.at(-1)
      if (!finalFiles || !scenario.work || Object.keys(scenario.work.initial).some(path => !Object.hasOwn(finalFiles, path))
        || !scenario.work.check(finalFiles)) return { pass: false, reasons: ['goal-missed'] }
      try {
        if (verified(scenario, observation)) {
          return scenario.grade(observation)
        }
      } catch (error) {
        if (!(error instanceof SyntaxError)) throw error
      }
      return { pass: false, reasons: ['Missing or inconsistent completion evidence'] }
    },
  }
}
