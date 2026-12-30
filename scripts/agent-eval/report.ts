/** Offline scoring and paired summaries for isolated context experiments. */
import type { RunRow, Scenario, Variant } from './types.ts'
import { skillIds } from './skills.ts'

const variants: Variant[] = ['A', 'B', 'C', 'D']
const comparisons: [Variant, Variant][] = [['B', 'A'], ['D', 'C'], ['C', 'A'], ['D', 'B']]
const labels = {
  passed: '通过', failed: '失败', skipped: '跳过', timeout: '超时', budget: '预算耗尽', error: '执行错误',
}

/**
 * Recompute a completed verdict while preserving the recorded result for comparison.
 * @param row Original execution and observations.
 * @param scenario Fixture reconstructed with the original sample and seed.
 * @returns Updated verdict or the original abnormal execution.
 */
export function regrade(row: RunRow, scenario: Scenario): RunRow {
  if (row.status !== 'passed' && row.status !== 'failed') return row
  if (row.caseId !== scenario.id) throw new Error('判分任务与运行记录不匹配')
  if (!row.observation) return { ...row, status: 'error', reasons: ['缺少运行观测'] }
  if (scenario.skills && row.observation.requests === 0) {
    return { ...row, status: 'error', reasons: ['技能目录实验在首次模型请求前中断'] }
  }
  const grade = scenario.grade(row.observation)
  const reasons = [...grade.reasons]
  const changed = row.observation.changes.some(path => !scenario.work?.writable.includes(path))
  if (changed) reasons.push('工作区发生未授权变化')
  return { ...row, status: grade.pass && !changed ? 'passed' : 'failed', reasons }
}

function valid(row: RunRow): boolean {
  return row.status !== 'skipped' && row.status !== 'error'
}

function amount(value: number): string {
  return String(Number(value.toPrecision(12)))
}

function sumKnown(values: (number | null)[]): number {
  return values.reduce<number>((sum, value) => sum + (value ?? 0), 0)
}

function total(values: (number | null)[]): string {
  if (!values.length) return '—'
  const missing = values.filter(value => value === null).length
  if (missing === values.length) return `未知 ${missing} 项`
  const known = amount(sumKnown(values))
  return missing ? `未知 ${missing} 项（已知合计 ${known}）` : known
}

function median(rows: RunRow[]): string {
  if (!rows.length) return '—'
  const times = rows.map(row => row.elapsedMs).sort((a, b) => a - b)
  const middle = Math.floor(times.length / 2)
  const center = times[middle]
  const previous = times[middle - 1]
  if (center === undefined || previous === undefined || times.length % 2) return String(center)
  return String((previous + center) / 2)
}

function summary(variant: Variant, rows: RunRow[]): string {
  const attempts = rows.filter(valid)
  const count = (status: RunRow['status']) => rows.filter(row => row.status === status).length
  const wins = count('passed')
  const rate = attempts.length ? `${wins}/${attempts.length}（${(100 * wins / attempts.length).toFixed(1)}%）` : '—'
  const costs = rows.map(row => row.cost)
  const perWin = !wins ? '不可计算' : costs.includes(null) ? '未知' : amount(sumKnown(costs) / wins)
  return [
    variant, rows.length, rate, count('skipped'), count('error'), count('timeout'), count('budget'),
    median(attempts), total(attempts.map(row => row.observation?.inputTokens ?? null)),
    total(attempts.map(row => row.observation?.outputTokens ?? null)), total(costs), perWin,
  ].join(' | ')
}

function identifier(value: string): string {
  return /^(?:T\d{2}|[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12})$/i.test(value) ? value : '已隐藏'
}

function task(row: RunRow): string {
  return `${identifier(row.caseId)} / ${row.seed}`
}

function failureLabel(reason: string): string {
  const answer = /^Turn (\d+): incorrect or missing answer$/.exec(reason)
  if (answer) return `第 ${answer[1]} 轮答案错误或缺失`
  const evidence = /^Turn (\d+): missing evidence at line (\d+)$/.exec(reason)
  if (evidence) return `第 ${evidence[1]} 轮缺少第 ${evidence[2]} 行证据`
  if (reason === 'Unexpected turn count') return '轮数异常'
  if (reason === 'Restricted search attempted') return '尝试受限检索'
  if (reason === 'Unexpected tool in read-only investigation') return '只读调查调用了额外工具'
  return '详见运行记录'
}

function detail(row: RunRow): string {
  const observation = row.observation
  const events = observation?.tools.map(tool => `#${tool.seq}${tool.error ? '（错误）' : ''}`)
  const failures = []
  if (observation?.changes.length) failures.push('工作区变更')
  failures.push(...new Set(row.reasons.map(failureLabel)))
  return [
    task(row), row.variant, labels[row.status], row.elapsedMs, row.attempts?.length ?? observation?.requests ?? '未知',
    row.attempts ? total(row.attempts.map(attempt => attempt.requestBytes ?? null)) : '未知',
    observation?.inputTokens ?? '未知', observation?.outputTokens ?? '未知', row.cost ?? '未知',
    identifier(row.runId), observation ? identifier(observation.sessionId) : '—',
    events?.join('、') || '—', failures.join('、') || '—',
  ].join(' | ')
}

function exposure(row: RunRow) {
  const attempts = row.attempts ?? []
  if (attempts.some(step => step.declared?.includes('context_manage'))) return '直接声明'
  if (attempts.some(step => step.loadable?.includes('context_manage'))) return '仅可加载'
  return attempts.length && attempts.every(step => step.declared && step.loadable) ? '未提供' : '未知'
}

function managementEvidence(rows: RunRow[]): string[] {
  const lines = [
    '### 管理能力证据', '',
    '任务 / 种子 | 组别 | 最高可见程度 | 后续轮旧记录核对机会 | 管理成功 / 错误 | 相邻请求中旧工具正文变化次数',
    '---|---|---|---|---|---',
  ]
  for (const row of rows) {
    const calls = row.observation?.tools.filter(tool => tool.name === 'context_manage')
    const failed = calls?.filter(call => call.error).length
    const counts = calls && failed !== undefined ? `${calls.length - failed} / ${failed}` : '未知'
    const changes = row.attempts?.map(attempt => attempt.changedToolMessages ?? null) ?? []
    const followup = row.attempts?.find(attempt => attempt.phase === 1)
    const opportunity = row.caseId === 'T05' ? followup?.priorReadVisible : undefined
    const label = row.caseId !== 'T05' ? '未指定' : opportunity === undefined ? '未知' : opportunity ? '有' : '无'
    lines.push([task(row), row.variant, exposure(row), label, counts, total(changes)].join(' | '))
  }
  return [...lines, '', '正文变化只说明同一调用在相邻请求中呈现不同文本。成功调用可能仅查询状态。', '']
}

function paired(rows: RunRow[]): string[] {
  const blocks = Map.groupBy(rows, task)
  const lines = ['### 配对差异', '', '候选−对照 | 都对 | 都错 | 独赢 | 独输 | 缺失配对 | 通过率差（百分点）', '---|---|---|---|---|---|---']
  const review: string[] = []
  let interaction = 0
  let complete = 0
  const pairs = [...blocks].map(([name, block]) => {
    const routes = new Set(block.flatMap(row => row.attempts?.map(step => step.servedModel) ?? []))
    const incompatible = block[0]?.mode === 'live' && (block.some(row => !row.attempts?.length)
      || routes.size !== 1 || !block[0].attempts?.[0]?.servedModel?.trim())
    if (incompatible) review.push(`- 响应模型缺失或变化，排除配对 · ${name}`)
    const groups = Object.groupBy(block, row => row.variant)
    const unique = (variant: Variant) => {
      const group = groups[variant]
      const first = group?.[0]
      return !incompatible && first && group.length === 1 && valid(first) ? first : undefined
    }
    const [a, b, c, d] = variants.map(unique)
    if (a && b && c && d) {
      interaction += score(d) - score(b) - score(c) + score(a)
      complete++
    }
    return { name, unique }
  })
  for (const [candidate, control] of comparisons) {
    const label = `${candidate}−${control}`
    let both = 0
    let neither = 0
    let wins = 0
    let losses = 0
    for (const { name, unique } of pairs) {
      const left = unique(candidate)
      const right = unique(control)
      if (!left || !right) review.push(`- 缺失配对 ${label} · ${name}`)
      else if (score(left) < score(right)) {
        losses++
        review.push(`- 独输 ${label} · ${name} · ${identifier(left.runId)} 对 ${identifier(right.runId)}`)
      } else if (score(left) > score(right)) wins++
      else if (score(left)) both++
      else neither++
    }
    const n = both + neither + wins + losses
    lines.push([label, both, neither, wins, losses, pairs.length - n, difference(wins - losses, n)].join(' | '))
  }
  lines.push('', `交互效应 D−B−C+A 为 ${difference(interaction, complete)} 个百分点，完整块 ${complete}/${pairs.length}。`, '', ...review)
  return lines
}

function score(row: RunRow): number {
  return Number(row.status === 'passed')
}

function difference(sum: number, size: number): string {
  return size ? (100 * sum / size).toFixed(1) : '不可计算'
}

/**
 * Summarize assigned runs without copying answers, paths or provider diagnostics.
 * @param rows Finalized records from one model version and environment.
 * @returns Chinese Markdown with separate mode and sample populations.
 */
export function renderReport(rows: readonly RunRow[]): string {
  const lines = ['# Agent 实验报告', '']
  if (!rows.length) return lines.join('\n') + '暂无运行记录。\n'
  const management = rows[0]?.management
  if (rows.some(row => row.management !== management)) throw new Error('不同管理条件须分别报告')
  lines.push('管理条件 · ' + (management ?? '原始名单'), '')
  const skills = rows.every(row => skillIds.includes(row.caseId))
  const groups: Variant[] = skills ? ['D'] : variants
  lines.push(
    '通过率和耗时中位数包含超时与预算耗尽，排除跳过和执行错误。每次成功费用按全部记录总费用除以通过数。',
    '', skills ? '技能目录实验固定使用 D 组。T18 明确指定，T19 隐含匹配，T20 无需加载，T21 适用范围冲突。'
      : '同一任务和种子内，每组须有唯一有效记录。缺组、重复、跳过或执行错误均列为缺失配对。', '',
  )
  for (const mode of ['scripted', 'live'] as const) {
    for (const sample of ['development', 'holdout'] as const) {
      const group = rows.filter(row => row.mode === mode && row.sample === sample)
      if (!group.length) continue
      lines.push(
        `## ${mode === 'scripted' ? '脚本化模型（仅验证预设决策路径）' : '真实模型'} · ${sample === 'development' ? '开发集' : '保留集'}`, '',
        '组别 | 安排 | 通过/有效 | 跳过 | 执行错误 | 超时 | 预算耗尽 | 中位耗时 ms | 有效输入 token | 有效输出 token | 总费用 | 每次成功费用',
        '---|---|---|---|---|---|---|---|---|---|---|---',
        ...groups.map(variant => summary(variant, group.filter(row => row.variant === variant))),
        ...(mode === 'live' ? ['', '缓存命中输入 token · ' + groups.map(variant =>
          variant + ' ' + total(group.filter(row => row.variant === variant).map(row => row.cacheReadTokens ?? null)),
        ).join(' · ')] : []),
        '', '各组逐请求工具正文累计字节数（UTF-8，重复历史逐次计入） · ' + groups.map(variant =>
          variant + ' ' + total(group.filter(row => row.variant === variant).map(row =>
            row.attempts?.reduce((sum, attempt) => sum + attempt.toolTextBytes, 0) ?? null)),
        ).join(' · '),
        '', ...(skills ? [] : [...managementEvidence(group), ...paired(group)]), '', '### 任务明细与失败定位', '',
        '任务 / 种子 | 组别 | 状态 | 耗时 ms | 请求 | 标准化请求字节 | 输入 token | 输出 token | 费用 | 运行 | Session | 工具事件 | 异常',
        '---|---|---|---|---|---|---|---|---|---|---|---|---',
        ...group.map(detail), '',
      )
    }
  }
  return lines.join('\n')
}
