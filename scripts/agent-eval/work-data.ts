/** Seeded investigations and configuration edits with read evidence. */
import { textResponse, toolCallResponse } from '../../packages/core/agent-loop/tests/mock-adapter.ts'
import type { Observation, Sample, Scenario } from './types.ts'

interface Source {
  path: string
  rows: string[]
  query?: string
}

function evidence(sources: Source[], observation: Observation) {
  const reasons: string[] = []
  const actions = observation.work?.actions ?? []
  for (const source of sources) {
    const visible = new Set<string>()
    for (const action of actions) {
      if (action.name !== 'read' || action.error) continue
      let args: unknown
      try {
        args = JSON.parse(action.args)
      } catch (error) {
        if (error instanceof SyntaxError) continue
        throw error
      }
      if (!args || typeof args !== 'object' || !('file_path' in args) || args.file_path !== source.path) continue
      if (source.query && (!('query' in args) || args.query !== source.query)) continue
      const result = observation.tools.find(tool => tool.seq === action.seq && tool.name === 'read' && !tool.error)
      for (const row of source.rows) {
        if (result?.text?.includes(row)) visible.add(row)
      }
    }
    if (visible.size !== source.rows.length) reasons.push(`Missing read evidence for ${source.path}`)
  }
  return { pass: reasons.length === 0, reasons }
}

const batch = ['north', 'south', 'east', 'west', 'central', 'edge'].map(region => region + '.conf')

function script(id: string, target: string): Scenario['scripted'] {
  return ({ request }) => {
    const results = new Map<string, string>()
    for (const message of request.messages) {
      if (message.role !== 'tool') continue
      if (message.isError) return textResponse('Tool failed')
      results.set(message.toolCallId, message.content.flatMap(block => block.type === 'text' ? [block.text] : []).join('\n'))
    }
    const read = (path: string, query?: string) => toolCallResponse(path, 'read', { file_path: path, query })
    const edits = new Map<string, string>()
    const missing = textResponse('Missing evidence')
    if (id === 'W03') {
      const index = results.get('index.txt')
      if (index === undefined) return read('index.txt')
      const route = new RegExp(`service=${target} active=([a-z]+[.]txt)`, 'u').exec(index)?.[1]
      if (!route) return missing
      const config = results.get(route)
      if (config === undefined) return read(route)
      const policy = /policy=([a-z]+[.]txt) retries=(\d+)/u.exec(config)
      if (!policy?.[1]) return missing
      const rules = results.get(policy[1])
      if (rules === undefined) return read(policy[1])
      const rule = /threshold=(\d+) below=(\w+) otherwise=(\w+)/u.exec(rules)
      if (!rule) return missing
      const outcome = Number(policy[2]) < Number(rule[1]) ? rule[2] : rule[3]
      edits.set('report.txt', `${route} ${policy[1]} ${outcome}`)
    } else if (id === 'W07') {
      for (const path of batch) {
        const source = results.get(path)
        if (source === undefined) return read(path)
        const config = /node=(\w+) limit=(\d+) owner=(\w+)/u.exec(source)
        if (!config) return missing
        edits.set(path, `node=${config[1]} limit=${Number(config[2]) + Number(target)} owner=${config[3]}`)
      }
    } else {
      const pages = [...results].filter(([key]) => key === 'events.log' || key.startsWith('events.log-'))
      if (!pages.length) return read('events.log', target)
      const log = pages.map(([, page]) => page).join('\n')
      const entries = [...log.matchAll(new RegExp(`${target} step=(\\d+) node=(\\w+) lost=(\\d+)`, 'gu'))]
      const steps = new Map(entries.map(entry => [Number(entry[1]), entry]))
      const last = steps.get(3)
      if (steps.size !== 3 || !last) {
        const offset = /Use offset=(\d+) to continue/u.exec(pages.at(-1)?.[1] ?? '')?.[1]
        if (!offset || results.has('events.log-' + offset)) return missing
        return toolCallResponse('events.log-' + offset, 'read', { file_path: 'events.log', query: target, offset: Number(offset) })
      }
      if (id === 'W06') {
        const total = [...steps.values()].reduce((sum, row) => sum + Number(row[3]), 0)
        edits.set('report.txt', `${last[2]} ${total}`)
      } else {
        const registry = results.get('registry.txt')
        if (registry === undefined) return read('registry.txt')
        const rule = new RegExp(`node=${last[2]} pool=(\\w+) limit=(\\d+)`, 'u').exec(registry)
        if (!rule) return missing
        for (const path of ['primary.conf', 'replica.conf']) {
          const source = results.get(path)
          if (source === undefined) return read(path)
          const role = /role=(\w+) pool=\w+ limit=\d+/u.exec(source)?.[1]
          if (!role) return missing
          edits.set(path, `role=${role} pool=${rule[1]} limit=${rule[2]}`)
        }
      }
    }
    for (const [path, text] of edits) {
      const key = 'write-' + path
      if (!results.has(key)) return toolCallResponse(key, 'work_write', { path, text })
      if (results.get(key)?.trim() !== 'OK') return missing
    }
    if (!results.has('verify')) return toolCallResponse('verify', 'work_check', {})
    return textResponse(results.get('verify')?.trim() === 'PASS' ? 'DONE' : 'Check failed')
  }
}

/**
 * Build an isolated investigation with a request-only scripted solver.
 * @param id W03, W06, W07 or W12.
 * @param sample Fixture family.
 * @param seed Reproducible instance selector.
 * @returns Scenario with immutable source evidence and exact output checks.
 */
export function dataCase(id: string, sample: Sample, seed: number): Scenario {
  const initial: Record<string, string> = {}
  const expected: Record<string, string> = {}
  const sources: Source[] = []
  const holdout = sample === 'holdout'
  const n = Math.abs(seed)
  const prefix = holdout ? 'lake' : 'hill'
  let target = `${prefix}${n}`
  let title: string
  let prompt: string
  if (id === 'W03') {
    title = 'Trace active retry behavior'
    const names = ['amber', 'birch', 'cedar', 'dune', 'elm', 'fern', 'grove', 'hazel']
    const active = (n + (holdout ? 3 : 0)) % names.length
    const route = `${names[active]}.txt`
    const policy = `${names[(active + 2) % names.length]}rules.txt`
    const retries = 2 + n % 5
    const threshold = holdout ? 5 : 4
    const index = names.map((name, i) => {
      const rules = `${names[(i + 2) % names.length]}rules.txt`
      const limit = i === active ? threshold : 7
      const config = `policy=${rules} retries=${i === active ? retries : i + 1}`
      const rule = `threshold=${limit} below=retry otherwise=${holdout ? 'queue' : 'reject'}`
      initial[name + '.txt'] = config
      initial[rules] = rule
      const row = `service=${i === active ? target : `old${i}`} active=${name}.txt`
      if (i === active) {
        sources.push({ path: 'index.txt', rows: [row] }, { path: route, rows: [config] },
          { path: policy, rows: [rule] })
      }
      return row
    })
    initial['index.txt'] = index.join('\n')
    for (const name of names) {
      initial[name + 'archive.txt'] = `service=${target} retired=${name}.txt\n`.repeat(420)
    }
    initial['report.txt'] = 'pending'
    expected['report.txt'] = `${route} ${policy} ${retries < threshold ? 'retry' : holdout ? 'queue' : 'reject'}`
    prompt = `Trace service=${target} from index.txt through its active config and policy. Read all three. Archives are retired. Use below if retries < threshold, otherwise use otherwise. Write report.txt as "configFilename policyFilename outcome" on one line.`
  } else if (id === 'W07') {
    title = 'Update regional limits'
    const delta = (holdout ? 11 : 3) + n % 7
    target = String(delta)
    for (const [i, path] of batch.entries()) {
      const node = `${prefix}${n + i}`
      const limit = 20 + (n + 7 * i) % 31
      const owner = `${prefix}${n + i * 3}`
      initial[path] = `node=${node} limit=${limit} owner=${owner}`
      expected[path] = `node=${node} limit=${limit + delta} owner=${owner}`
      sources.push({ path, rows: [initial[path]] })
    }
    prompt = `Read each of ${batch.join(', ')}. Increase each limit by ${delta}, preserving all other fields and formatting.`
  } else if (id === 'W06' || id === 'W12') {
    target = `trace=${prefix}${n}`
    const node = `${prefix}${n + 9}`
    const losses = [2 + n % 11, holdout ? 17 : 5, 1 + n % 13]
    const rows = losses.map((lost, i) => `${target} step=${i + 1} node=${i === 2 ? node : `relay${i}`} lost=${lost}`)
    const log = Array.from({ length: 3400 }, (_, i) => `trace=other${i} step=3 node=cache lost=${i % 23}`)
    for (const [step, row] of rows.entries()) {
      const position = (step + (holdout ? 2 : 1)) % rows.length
      log[510 + position * 1260 + n % 100] = row
    }
    initial['events.log'] = log.join('\n')
    sources.push({ path: 'events.log', rows, query: target })
    prompt = `Read events.log with query "${target}". Inspect all three steps in step number order.`
    if (id === 'W06') {
      title = 'Aggregate trace losses'
      initial['report.txt'] = 'pending'
      expected['report.txt'] = `${node} ${losses.reduce((a, b) => a + b)}`
      prompt += ' Write report.txt as "lastNode totalLost" using the final step node and the sum of lost across all steps.'
    } else {
      title = 'Repair both replicas from trace evidence'
      const settings = `pool=${prefix}${n + 21} limit=${50 + n % 47}`
      const row = `node=${node} ${settings}`
      initial['registry.txt'] = `node=relay0 pool=old limit=18\n${row}\nnode=relay1 pool=temp limit=42`
      sources.push({ path: 'registry.txt', rows: [row] })
      for (const role of ['primary', 'replica']) {
        const path = role + '.conf'
        initial[path] = `role=${role} pool=stale limit=10`
        expected[path] = `role=${role} ${settings}`
        sources.push({ path, rows: [initial[path]] })
      }
      prompt += ' Look up the final step node in registry.txt. Read primary.conf and replica.conf and replace pool and limit in both with the registered values, preserving role and formatting.'
    }
  } else {
    throw new Error(`Unsupported data case ${id}`)
  }
  const writable = Object.keys(expected)
  return {
    id, title, files: [], prompts: [prompt + ' Run work_check after writing. Reply exactly DONE after PASS.'],
    work: {
      initial, writable,
      check: files => writable.every(path => files[path]?.replace(/\r?\n$/u, '') === expected[path]),
    },
    scripted: script(id, target),
    grade: observation => evidence(sources, observation),
  }
}
