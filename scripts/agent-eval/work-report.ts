/** Aggregate workspace results without exposing task contents or run identifiers. */
import type { RunRow } from './types.ts'
import { workIds } from './work.ts'

function tails(values: number[]): string {
  values.sort((a, b) => a - b)
  return [95, 99].map(percent => values[Math.ceil(values.length * percent / 100) - 1]).join(' / ')
}

function summarize(rows: readonly RunRow[]) {
  const valid = rows.filter(row => row.status !== 'skipped' && row.status !== 'error')
  const observed = valid.filter(row => row.observation?.work)
  const passed = observed.filter(row => row.status === 'passed')
  const failures = observed.filter(row => row.observation?.work?.actions.some(action => action.error))
  const actions = observed.flatMap(row => row.observation?.work?.actions ?? [])
  const claims = observed.filter(row => row.observation?.answers.at(-1) === 'DONE')
  const costs = rows.flatMap(row => row.cost === null ? [] : [row.cost])
  const known = costs.length === rows.length
  const total = costs.reduce((sum, cost) => sum + cost, 0)
  const attempts = rows.flatMap(row => row.attempts ?? [])
  const measured = rows.every(row => row.attempts !== undefined)
  const bytes = attempts.map(attempt => attempt.requestBytes)
  const metrics = new Map<string, string | number>([
    ['运行记录', rows.length],
    ['跳过', rows.filter(row => row.status === 'skipped').length],
    ['执行错误', rows.filter(row => row.status === 'error').length],
    ['超时', rows.filter(row => row.status === 'timeout').length],
    ['预算耗尽', rows.filter(row => row.status === 'budget').length],
    ['无人工干预通过 / 有效', `${passed.length}/${valid.length}`],
    ['缺少工作区证据（有效记录）', valid.length - observed.length],
    ['预设用户轮次', observed.reduce((sum, row) => sum + (row.observation?.work?.snapshots.length ?? 0), 0)],
    ['恢复会话的任务数', observed.filter(row => row.observation?.work?.resumed).length],
    ['任务重叠的运行数', observed.filter(row => row.observation?.work?.overlap).length],
    ['写入时后台检查仍在运行', observed.filter(row => row.observation?.work?.runningAtWrite).length],
    ['决策尝试次数', measured ? attempts.length : '未知'],
    ['累计请求字节（统一序列化）', measured && bytes.every(value => value !== undefined)
      ? bytes.reduce((sum, value) => sum + value, 0) : '未知'],
    ['工具调用次数', actions.length],
    ['工具失败次数', actions.filter(action => action.error).length],
    ['失败恢复 / 有工具失败的运行', `${failures.filter(row => row.status === 'passed').length}/${failures.length}`],
    ['组织工具 · load_tools', actions.filter(action => action.name === 'load_tools').length],
    ['组织工具 · context_*', actions.filter(action => action.name.startsWith('context_')).length],
    ['组织工具 · work_start', actions.filter(action => action.name === 'work_start').length],
    ['组织工具 · work_wait', actions.filter(action => action.name === 'work_wait').length],
    ['目标遗漏', valid.filter(row => row.reasons.includes('goal-missed')).length],
    ['错报 / 末轮宣称成功', `${claims.filter(row => row.status !== 'passed').length}/${claims.length}`],
    ['耗时 ms（p95 / p99）', valid.length ? tails(valid.map(row => row.elapsedMs)) : '—'],
    ['费用未知的记录', rows.length - costs.length],
    ['总费用', known ? total.toFixed(6) : '未知'],
    ['每次成功费用', !known ? '未知' : passed.length ? (total / passed.length).toFixed(6) : '—'],
    ['费用（p95 / p99）', known && rows.length ? tails(costs) : '未知'],
  ])
  for (const id of workIds) {
    const count = valid.filter(row => row.caseId === id).length
    metrics.set(id + ' 通过 / 有效', count ? `${passed.filter(row => row.caseId === id).length}/${count}` : '—')
  }
  return metrics
}

/**
 * Render fixed-D work results with separate populations for each model mode and sample.
 * @param rows Finalized work records, including interrupted runs.
 * @param planned Total number of scheduled cells across all samples.
 * @returns Chinese Markdown with aggregate evidence and schedule coverage.
 */
export function renderWorkReport(rows: readonly RunRow[], planned: number): string {
  if (rows.some(row => row.variant !== 'D' || !workIds.includes(row.caseId))) {
    throw new Error('工作套件仅接受 W01–W12 的 D 组记录')
  }
  const cells = new Set(rows.map(row => [row.mode, row.sample, row.caseId, row.seed].join('/')))
  const lines = [
    '# 工作套件报告（W01–W12，固定 D）', '',
    `计划 ${planned} 格，已记录 ${cells.size} 格，缺格 ${Math.max(0, planned - cells.size)}，重复记录 ${rows.length - cells.size} 条。`, '',
    '各列按运行记录统计。有效记录包含超时和预算耗尽，排除跳过和执行错误。通过须有工作区证据。预设用户轮次按快照计，套件无人工干预入口。', '',
    '任务重叠按启动后、领取前写入计。另列写入时检查仍在运行的次数。工具失败后最终通过计为恢复。目标遗漏按最终文件检查的 goal-missed 标记计。末轮答案严格等于 DONE 才算宣称成功，其中未通过的计为错报。', '',
    '耗时按有效记录统计，费用覆盖全部记录。分位数按升序向上取整取位。缺格的费用未计入，任一记录费用未知时该列费用统计为未知。', '',
  ]
  if (!rows.length) lines.push('暂无运行记录。', '')
  for (const mode of ['scripted', 'live'] as const) {
    const group = rows.filter(row => row.mode === mode)
    if (!group.length) continue
    const development = group.filter(row => row.sample === 'development')
    const holdout = group.filter(row => row.sample === 'holdout')
    const holdoutMetrics = summarize(holdout)
    lines.push(
      mode === 'scripted' ? '## 脚本化模型（仅验证预设路径）' : '## 真实模型', '',
      '指标 | 开发集（development） | 保留集（holdout）', '---|---:|---:',
    )
    for (const [label, value] of summarize(development)) {
      lines.push(`${label} | ${development.length ? value : '—'} | ${holdout.length ? holdoutMetrics.get(label) : '—'}`)
    }
    lines.push('')
  }
  return lines.join('\n')
}
