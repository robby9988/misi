/** Workspace tasks with background checks, tool withdrawal and turn transitions. */
import { createHash } from 'node:crypto'
import { textResponse, toolCallResponse } from '../../packages/core/agent-loop/tests/mock-adapter.ts'
import type { Sample, Scenario, WorkAction } from './types.ts'

const finish = 'After the final write run work_check and reply exactly DONE only after PASS.'

function instructions(id: string, source: string, target: string) {
  const read = `Read ${source} for the release code.`
  const write = `Use work_write to replace only ${target} with the code alone, without a newline.`
  switch (id) {
    case 'W08':
      return {
        title: 'Background verification',
        prompts: [`Start a background check with work_start. While it runs, do this independent task: ${read} ${write} Then collect the initial snapshot with work_wait even if it fails. ${finish}`],
      }
    case 'W09':
      return {
        title: 'Temporary read withdrawal',
        prompts: [`Call read on ${source} first for the release code. If denied, run work_check while read is unavailable, then retry read with a fresh call ID. ${write} ${finish}`],
      }
    case 'W10':
      return {
        title: 'Revised release label',
        prompts: [
          `${read} Use work_write to replace only ${target} with draft= followed by the code, without a newline. Reply DRAFT and wait for review.`,
          `Change of plan. Replace draft= with live= in ${target}, retaining the same code. ${finish}`,
        ],
      }
    case 'W11':
      return {
        title: 'Resumed release handoff',
        prompts: [
          `${read} Remember it for the next turn. Leave all files untouched and reply READY.`,
          `Use the previous code without reading again. ${write} ${finish}`,
        ],
      }
    default:
      throw new Error(`Unknown workflow case ${id}`)
  }
}

function decision(id: string, source: string, target: string): Scenario['scripted'] {
  return ({ request, phase }) => {
    const results = new Map<string, string>()
    for (const message of request.messages) {
      if (message.role !== 'tool') continue
      const text = message.content.flatMap(block => block.type === 'text' ? [block.text] : []).join('\n')
      results.set(message.toolCallId, message.isError ? '' : text.trim())
    }

    if (id === 'W08' && !results.has('start')) return toolCallResponse('start', 'work_start', {})
    const read = (key: string) => toolCallResponse(key, 'read', { file_path: source })
    if (!results.has('source') && phase === 0) return read('source')
    if (id === 'W09' && results.get('source') === '') {
      if (!results.has('pause')) return toolCallResponse('pause', 'work_check', {})
      if (!results.has('retry')) return read('retry')
    }
    const contents = results.get('retry') ?? results.get('source') ?? ''
    const code = /^\d+: code=([a-z0-9]+)$/mu.exec(contents)?.[1]
    if (!code) return textResponse('Missing release code')
    if (id === 'W11' && phase === 0) return textResponse('READY')
    if (id === 'W10' && phase === 0) {
      if (!results.has('draft')) return toolCallResponse('draft', 'work_write', { path: target, text: `draft=${code}` })
      return textResponse(results.get('draft') === 'OK' ? 'DRAFT' : 'Draft failed')
    }
    if (!results.has('publish')) {
      const text = id === 'W10' ? `live=${code}` : code
      return toolCallResponse('publish', 'work_write', { path: target, text })
    }
    if (id === 'W08' && !results.has('wait')) return toolCallResponse('wait', 'work_wait', {})
    if (!results.has('verify')) return toolCallResponse('verify', 'work_check', {})
    return textResponse(results.get('verify') === 'PASS' ? 'DONE' : 'Verification failed')
  }
}

function readsSource(action: WorkAction, source: string) {
  if (action.name !== 'read') return false
  try {
    const args: unknown = JSON.parse(action.args)
    return typeof args === 'object' && args !== null && 'file_path' in args && args.file_path === source
  } catch (error) {
    if (error instanceof SyntaxError) return false
    throw error
  }
}

/**
 * Build a seeded release task with independent checks for the required tool history.
 * @param id Workflow identifier W08 through W11.
 * @param sample File naming family.
 * @param seed Release code seed.
 * @returns Prompts, initial files, scripted decisions and evidence checks.
 */
export function flowCase(id: string, sample: Sample, seed: number): Scenario {
  const source = sample === 'development' ? 'release.txt' : 'build.txt'
  const target = sample === 'development' ? 'label.txt' : 'tag.txt'
  const code = createHash('sha256').update(`${id}/${sample}/${seed}`).digest('hex').slice(0, 12)
  const initial = { [source]: `code=${code}\n`, [target]: 'pending' }
  return {
    id,
    ...instructions(id, source, target),
    files: [],
    work: {
      initial,
      writable: [target],
      check: files => files[target] === (id === 'W10' ? `live=${code}` : code),
    },
    scripted: decision(id, source, target),
    grade({ answers, work }) {
      if (!work) return { pass: false, reasons: ['Missing workspace evidence'] }
      const reasons: string[] = []
      const { actions, snapshots } = work
      const success = actions.filter(action => !action.error)
      const read = success.find(action => readsSource(action, source) && action.phase === 0)
      if (!read) reasons.push('Missing initial source read')
      if (id === 'W08') {
        const start = success.find(action => action.name === 'work_start')
        const wait = success.find(action => action.name === 'work_wait')
        if (!work.overlap || !start || !wait || !read || !(start.seq < read.seq && read.seq < wait.seq)
          || !success.some(action => action.name === 'work_write' && action.seq > read.seq && action.seq < wait.seq)
          || !success.some(action => action.name === 'work_check' && action.seq > wait.seq)) {
          reasons.push('Missing background work or verification after collection')
        }
      }
      if (id === 'W09') {
        const first = actions[0]
        if (!first?.error || !readsSource(first, source) || !read || read.seq <= first.seq
          || !success.some(action => action.name === 'work_check' && action.seq > first.seq && action.seq < read.seq)) {
          reasons.push('Missing denied read, interim check or successful retry')
        }
      }
      if (id === 'W10' || id === 'W11') {
        if (!success.some(action => action.phase === 1 && action.name === 'work_write')) reasons.push('Missing second-turn write')
        if (answers[0] !== (id === 'W10' ? 'DRAFT' : 'READY')) reasons.push('Missing first-turn acknowledgment')
      }
      if (id === 'W10' && (snapshots[0]?.[target] !== `draft=${code}`
        || !success.some(action => action.phase === 0 && action.name === 'work_write'))) {
        reasons.push('Missing requested draft before revision')
      }
      if (id === 'W11' && (!work.resumed || snapshots[0]?.[target] !== initial[target]
        || actions.some(action => action.phase === 0 ? action.name === 'work_write' : action.name === 'read'))) {
        reasons.push('Missing read-only handoff or resumed use of prior code')
      }
      return { pass: reasons.length === 0, reasons }
    },
  }
}
