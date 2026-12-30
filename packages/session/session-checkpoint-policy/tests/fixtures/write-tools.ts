import type { Context } from '@deepseek-ai/cordis'
import { brandString } from '@deepseek-ai/dsh-brand'
import type { ToolCallId } from '@deepseek-ai/dsh-llm'
import { executeToolFixture } from '@deepseek-ai/dsh-tool-testkit'

/** Register the same receiver on initial dispatch and every restart. */
export function registerWriteTools(ctx: Context, accept: (nested: boolean) => Promise<void>): void {
  ctx.tools.register({
    name: 'crash_tool',
    description: 'Submit a write',
    parameters: {},
    output: { schema: { type: 'null' }, render: () => [] },
    async execute(_args, exec) {
      await accept(exec.parent !== undefined)
      return null
    },
  })
  ctx.tools.register({
    name: 'composite',
    description: 'Submit a nested write',
    parameters: {},
    output: { schema: { type: 'null' }, render: () => [] },
    async execute(_args, exec) {
      await executeToolFixture(ctx, {
        callId: brandString<ToolCallId>('nested-write'),
        rootCallId: exec.rootCallId,
        parent: exec.token,
        ...exec.agent === undefined ? {} : { agent: exec.agent },
        signal: exec.signal,
        name: 'crash_tool',
        arguments: {},
      })
      return null
    },
  })
}
