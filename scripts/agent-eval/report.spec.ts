/** Offline verdicts, paired populations and disclosure limits. */
import { expect, it } from 'vitest'
import { regrade, renderReport } from './report.ts'
import type { RunRow, Scenario, Variant } from './types.ts'

function runId(variant: Variant): string {
  return `01234567-89ab-4def-8123-01234567890${variant}`
}

function row(variant: Variant, overrides: Partial<RunRow> = {}): RunRow {
  return {
    runId: runId(variant), caseId: 'T05', variant, sample: 'development', seed: 17,
    mode: 'scripted', status: 'passed', elapsedMs: 10, cost: 0, reasons: [],
    observation: {
      sessionId: 'session-1', answers: ['private-answer'], changes: [], requests: 2,
      inputTokens: 100, outputTokens: null, tools: [{ name: 'private-tool', seq: 41, error: true }],
    },
    ...overrides,
  }
}

const scenario: Scenario = {
  id: 'T05', title: '版本核验', prompts: [], files: [], scripted: () => [],
  grade: observation => observation.answers[0] === 'private-answer'
    ? { pass: true, reasons: [] }
    : { pass: false, reasons: ['版本混用'] },
}

it('重新判分保留原始结果，单独检查工作区变化和错误答案', () => {
  const original = row('A', { status: 'failed', reasons: ['旧判分'] })
  expect(regrade(original, scenario)).toMatchObject({ status: 'passed', reasons: [] })
  expect(original).toMatchObject({ status: 'failed', reasons: ['旧判分'] })
  original.observation!.changes.push('private-file')
  expect(regrade(original, scenario)).toMatchObject({ status: 'failed', reasons: ['工作区发生未授权变化'] })
  original.observation!.answers = []
  expect(regrade(original, scenario).reasons).toEqual(['版本混用', '工作区发生未授权变化'])
})

it('拒绝任务错配和缺失观测，保留异常终止状态', () => {
  expect(() => regrade(row('A', { caseId: 'T01' }), scenario)).toThrow('不匹配')
  expect(regrade(row('A', { observation: null }), scenario).status).toBe('error')
  for (const status of ['timeout', 'budget', 'skipped', 'error'] as const) {
    const original = row('A', { status })
    expect(regrade(original, scenario)).toBe(original)
  }
})

it('对照组逐块计算四种结果、交互效应和独输位置', () => {
  const report = renderReport([
    row('A'), row('B', { status: 'failed', reasons: ['Turn 2: missing evidence at line 13', 'private-value'] }),
    row('C'), row('D', { status: 'timeout' }),
  ])
  expect(report).toContain('第 2 轮缺少第 13 行证据、详见运行记录')
  expect(report).not.toContain('private-value')
  expect(report).toContain('B−A | 0 | 0 | 0 | 1 | 0 | -100.0')
  expect(report).toContain('D−C | 0 | 0 | 0 | 1 | 0 | -100.0')
  expect(report).toContain('C−A | 1 | 0 | 0 | 0 | 0 | 0.0')
  expect(report).toContain('D−B | 0 | 1 | 0 | 0 | 0 | 0.0')
  expect(report).toContain(`独输 B−A · T05 / 17 · ${runId('B')} 对 ${runId('A')}`)
  expect(report).toContain('D−B−C+A 为 0.0 个百分点，完整块 1/1')
  const gain = renderReport([row('A'), row('B'), row('C', { status: 'budget' }), row('D')])
  expect(gain).toContain('D−C | 0 | 0 | 1 | 0 | 0 | 100.0')
  expect(gain).toContain('D−B−C+A 为 100.0 个百分点')
})

it('分开脚本、真实模型与保留集，同一任务种子重复或缺组时显示未配对', () => {
  const report = renderReport([
    row('A'), row('A'), row('B'), row('D', { status: 'skipped' }), row('C', { status: 'error' }),
    row('A', { mode: 'live' }), row('B', { sample: 'holdout' }), row('B', { seed: 18 }),
    row('A', { caseId: 'T04' }),
  ])
  expect(report).toContain('脚本化模型')
  expect(report).toContain('真实模型 · 开发集')
  expect(report).toContain('保留集')
  expect(report).toContain('B−A | 0 | 0 | 0 | 0 | 3 | 不可计算')
  expect(report.match(/缺失配对 B−A/g)).toHaveLength(5)
  expect(report).toContain('缺失配对 D−C · T05 / 17')
  expect(renderReport([])).toContain('暂无运行记录')
})

it('纳入失败和超限费用，执行错误保留支出，未知值单列', () => {
  const report = renderReport([
    row('A', { cost: 0.1 }), row('A', { seed: 18, cost: 0.2, status: 'failed', elapsedMs: 30 }),
    row('A', { seed: 19, cost: 0.3, status: 'timeout', elapsedMs: 100 }),
    row('A', { seed: 20, cost: 0.4, status: 'budget', elapsedMs: 40 }),
    row('A', { seed: 21, cost: 1, status: 'error' }), row('A', { seed: 22, status: 'skipped' }),
    row('B', { cost: null }), row('B', { seed: 18, cost: 2, observation: null, status: 'timeout' }),
    row('C', { status: 'failed' }),
  ].map(record => ({ ...record, mode: 'live' as const })))
  expect(report).toContain('A | 6 | 1/4（25.0%） | 1 | 1 | 1 | 1 | 35 | 400 | 未知 4 项 | 2 | 2')
  expect(report).toContain('未知 1 项（已知合计 100） | 未知 2 项 | 未知 1 项（已知合计 2） | 未知')
  expect(report).toContain('C | 1 | 0/1（0.0%） | 0 | 0 | 0 | 0 | 10 | 100 | 未知 1 项 | 0 | 不可计算')
})

it('隔离管理条件，缺少旧证据时保留未知，响应路由漂移时不配对', () => {
  expect(() => renderReport([row('A'), row('B', { management: 'available' })])).toThrow('分别报告')
  expect(renderReport([row('A')])).toContain('T05 / 17 | A | 未知')
  const attempt = { phase: 0, startMs: 0, elapsedMs: 1, toolTextBytes: 0, inputTokens: 1, outputTokens: 1 }
  const report = renderReport([
    row('A', { mode: 'live', attempts: [{ ...attempt, servedModel: 'one' }] }),
    row('B', { mode: 'live', attempts: [{ ...attempt, servedModel: 'two' }] }),
  ])
  expect(report).toContain('响应模型缺失或变化')
  expect(report).toContain('B−A | 0 | 0 | 0 | 0 | 1 | 不可计算')
})

it('报告仅展示运行和事件定位，隐藏答案、路径、工具原文与异常中的凭据', () => {
  const record = row('A', { status: 'error', reasons: ['Bearer private-secret'] })
  record.observation!.changes.push('private-path')
  record.observation!.sessionId = 'sk-private-token'
  const report = renderReport([record])
  expect(report).toContain(`${runId('A')} | 已隐藏 | #41（错误） | 工作区变更`)
  expect(report).not.toContain('private')
})
