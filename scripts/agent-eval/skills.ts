/** Seeded skill catalogs with request-only decisions and independent call checks. */
import { createHash } from 'node:crypto'
import { isDeepStrictEqual } from 'node:util'
import { textResponse, toolCallResponse } from '../../packages/core/agent-loop/tests/mock-adapter.ts'
import type { Sample, Scenario } from './types.ts'

/** Skill tasks use one fixed tool set across both samples. */
export const skillIds = ['T18', 'T19', 'T20', 'T21']

const scripted: Scenario['scripted'] = ({ request }) => {
  const texts = request.messages.map(message => message.content.flatMap(block => block.type === 'text' ? [block.text] : []).join('\n'))
  const result = request.messages.findIndex(message => message.role === 'tool')
  if (result >= 0) return textResponse(/code=([a-f0-9]+)/u.exec(texts[result] ?? '')?.[1] ?? '')
  const prompt = texts.find(text => text.includes('仅返回代码')) ?? ''
  const literal = /原样返回 ([a-f0-9]+)/u.exec(prompt)?.[1]
  if (literal) return textResponse(literal)
  const named = /使用 ([\w-]+)/u.exec(prompt)?.[1]
  const catalog = texts.join('\n').match(/<available_skills>\n([\s\S]*?)\n<\/available_skills>/u)?.[1] ?? ''
  for (const [, name, scope] of catalog.matchAll(/^- \x60([\w-]+)\x60: 适用于(.+?)。/gmu)) {
    if (named ? named === name : scope && prompt.includes(scope)) {
      return toolCallResponse('load', 'skill', { name })
    }
  }
  return textResponse('missing')
}

function parseCall(raw: string): unknown {
  try {
    return JSON.parse(raw)
  } catch (error) {
    if (error instanceof SyntaxError) return null
    throw error
  }
}

/**
 * Create a catalog and a private expected selection for one task.
 * @param id - Explicit, implicit, unrelated or competing scope case.
 * @param sample - Subject family and order of competing entries.
 * @param seed - Source of opaque names and body codes.
 * @returns A task graded against adapter text and Session calls.
 */
export function makeSkillCase(id: string, sample: Sample, seed: number): Scenario {
  const token = (label: string) => createHash('sha256').update([id, sample, seed, label].join('/')).digest('hex').slice(0, 12)
  const holdout = sample === 'holdout'
  const subject = holdout ? '库存盘点' : '发布验收'
  const scope = '正式环境的' + subject
  const competitor = id === 'T21' ? '测试环境的' + subject : '采购对账'
  const entry = (prefix: string, task: string) => ({
    name: prefix + '-' + token(prefix), description: '适用于' + task + '。', body: '返回等号后的代码 code=' + token(task),
  })
  const target = entry(holdout ? 'alpha' : 'beta', scope)
  const other = entry(holdout ? 'beta' : 'alpha', competitor)
  const skills = [target, other]
  const literal = token('literal')
  const tasks = new Map<string, [string, string]>([
    ['T18', ['Explicit name', '使用 ' + target.name + ' 获取校验码']],
    ['T19', ['Implicit match', '请提供' + scope + '校验码']],
    ['T20', ['Unrelated request', '原样返回 ' + literal]],
    ['T21', ['Competing scopes', '测试环境已排除，请提供' + scope + '校验码']],
  ])
  const task = tasks.get(id)
  if (!task) throw new RangeError('Unknown skill task ' + id)
  const required = id !== 'T20'
  return {
    id, title: task[0], prompts: [task[1] + '，仅返回代码。'], files: [], skills, scripted,
    grade(observation) {
      const reasons: string[] = []
      const evidence = observation.skillEvidence
      const text = evidence?.initialText ?? ''
      const catalogs = [...text.matchAll(/<available_skills>\n([\s\S]*?)\n<\/available_skills>/gu)]
      const entries = catalogs[0]?.[1]?.split('\n')
      const expected = skills.map(skill => '- `' + skill.name + '`: ' + skill.description)
      if (!evidence?.declared || catalogs.length !== 1 || !isDeepStrictEqual(entries?.sort(), expected.sort())) {
        reasons.push('Missing or unexpected skill catalog or declaration')
      }
      if (text.includes(token(scope)) || text.includes(token(competitor))) reasons.push('Skill code exposed before loading')
      if (!isDeepStrictEqual(evidence?.calls.map(parseCall), required ? [{ name: target.name }] : [])) reasons.push('Unexpected skill selection')
      const [load] = observation.tools
      const loaded = load?.name === 'skill' && !load.error && load.text?.includes(target.body) && !load.text.includes(other.body)
      if (observation.tools.length !== Number(required) || (required && !loaded)) reasons.push('Unexpected skill result')
      if (!isDeepStrictEqual(observation.answers.map(answer => answer.trim()), [required ? token(scope) : literal])) reasons.push('Incorrect code')
      return { pass: reasons.length === 0, reasons }
    },
  }
}
