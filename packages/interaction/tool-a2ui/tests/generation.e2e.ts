/** Explicit provider evaluation with anonymized per-task metrics. */
import { Context } from '@deepseek-ai/cordis'
import DeepSeekAuth from '@deepseek-ai/dsh-deepseek-auth'
import * as DeepSeek from '@deepseek-ai/dsh-llm-deepseek-api-key'
import { afterAll, beforeAll, describe, expect, it } from 'vitest'
import { generationHarness, measure, tasks } from './generation.ts'

describe.skipIf(!process.env.DEEPSEEK_API_KEY || process.env.DSH_A2UI_EVAL !== '1')('DeepSeek A2UI generation', () => {
  const ctx = new Context()
  const scores: Awaited<ReturnType<typeof measure>>[] = []
  beforeAll(async () => {
    await generationHarness(ctx)
    await ctx.plugin(DeepSeekAuth)
    await ctx.plugin(DeepSeek)
  })
  afterAll(async () => {
    await ctx.fiber.dispose()
    console.info(JSON.stringify({
      total: tasks.length, completed: scores.length,
      firstPass: scores.filter(score => score.firstPass).length,
      oneRepair: scores.filter(score => score.oneRepair).length,
      passed: scores.filter(score => score.passed).length,
    }))
  })
  it.each(tasks.map((task, index) => ({ task, index })))('task $index', async ({ task, index }) => {
    const score = await measure(ctx, task, 'deepseek-official', 'deepseek-v4-flash', index)
    scores.push(score)
    console.info(JSON.stringify(score))
    expect(score.passed).toBe(true)
  }, 180_000)
})
