/** Offline checks for work report populations, denominators and disclosure. */
import { expect, it } from 'vitest'
import { renderWorkReport } from './work-report.ts'
import type { RunRow } from './types.ts'

function row(overrides: Partial<RunRow> = {}, answer = 'DONE'): RunRow {
  return {
    runId: 'private-run', caseId: 'W01', variant: 'D', sample: 'development', seed: 1,
    mode: 'scripted', status: 'passed', elapsedMs: 10, cost: 0, reasons: [],
    observation: {
      sessionId: 'private-session', answers: ['private-answer', answer], changes: ['private-path'],
      requests: 2, inputTokens: null, outputTokens: null,
      tools: [{ name: 'private-tool', text: 'private-text', seq: 1, error: true }],
      work: {
        snapshots: [{}, { file: 'private-content' }], resumed: true, overlap: true,
        actions: ['load_tools', 'context_private', 'work_start', 'work_wait', 'private-tool'].map((name, seq) => ({
          name, seq, phase: 0, args: 'private-args', error: seq === 0,
        })),
      },
    },
    ...overrides,
  }
}

it('按运行计恢复和错报，仅接受严格的末轮 DONE，并隐藏工作区和会话数据', () => {
  const rows = ['DONE', ' DONE', 'DONE\n', 'private-answer'].map((answer, index) =>
    row({ status: 'failed', reasons: ['goal-missed', 'private-reason'], seed: index + 2 }, answer))
  const report = renderWorkReport([row(), ...rows], 5)
  expect(report).toContain('错报 / 末轮宣称成功 | 1/2')
  expect(report).toContain('目标遗漏 | 4 | —')
  expect(report).toContain('无人工干预通过 / 有效 | 1/5')
  expect(report).toContain('预设用户轮次 | 10')
  expect(report).toContain('工具调用次数 | 25')
  expect(report).toContain('失败恢复 / 有工具失败的运行 | 1/5')
  for (const name of ['load_tools', 'context_*', 'work_start', 'work_wait']) {
    expect(report).toContain(`组织工具 · ${name} | 5`)
  }
  expect(report).not.toContain('private')
})

it('脚本与真实模型分表，开发集和保留集分列，费用未知独立传播', () => {
  const rows = Array.from({ length: 100 }, (_, seed) =>
    row({ mode: 'live', seed, elapsedMs: seed + 1, cost: seed + 2 }))
  const report = renderWorkReport([
    row(), ...rows, row({ caseId: 'W12', mode: 'live', sample: 'holdout', cost: null }),
  ], 102)
  expect(report).toContain('脚本化模型')
  expect(report).toContain('总费用 | 0.000000 | —')
  expect(report).toContain('真实模型')
  expect(report).toContain('W12 通过 / 有效 | — | 1/1')
  expect(report).toContain('耗时 ms（p95 / p99） | 95 / 99 | 10 / 10')
  expect(report).toContain('费用（p95 / p99） | 96 / 100 | 未知')
  expect(report).toContain('每次成功费用 | 51.500000 | 未知')
})

it('缺格独立于重复记录、超时、执行错误和缺失证据', () => {
  const report = renderWorkReport([
    row({ observation: null }), row({ observation: null, status: 'timeout' }),
    row({ seed: 2, status: 'error', observation: null }),
  ], 3)
  expect(report).toContain('计划 3 格，已记录 2 格，缺格 1，重复记录 1 条')
  expect(report).toContain('无人工干预通过 / 有效 | 0/2')
  expect(report).toContain('缺少工作区证据（有效记录） | 2')
  expect(renderWorkReport([], 12)).toContain('缺格 12')
  expect(() => renderWorkReport([row({ variant: 'A' })], 1)).toThrow('D 组')
  expect(() => renderWorkReport([row({ caseId: 'private' })], 1)).toThrow('W01–W12')
})
