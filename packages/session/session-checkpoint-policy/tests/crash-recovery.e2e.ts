import { appendFile, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { execa } from 'execa'
import { Context } from '@deepseek-ai/cordis'
import { afterEach, describe, expect, it, vi } from 'vitest'
import SessionStore, {
  type SessionId, TOOL_OUTCOME_UNKNOWN, interruptedTurnClosers,
  type SessionEvent,
} from '@deepseek-ai/dsh-session'
import * as JsonlSessionPersistence from '@deepseek-ai/dsh-session-persistence-jsonl'
import { brandString } from '@deepseek-ai/dsh-brand'
import AgentLoop from '@deepseek-ai/dsh-agent-loop'
import { mountAgentLoopTestDependencies } from '@deepseek-ai/dsh-agent-loop-testkit'
import * as checkpointPolicy from '../src/index.ts'
import { registerWriteTools } from './fixtures/write-tools.ts'

const repoRoot = fileURLToPath(new URL('../../../../', import.meta.url))
const childScript = fileURLToPath(new URL('./fixtures/crash-child.ts', import.meta.url))
const tsxLoader = import.meta.resolve('tsx')
const sessionId = brandString<SessionId>('semantic-checkpoint-crash')
const roots: string[] = []
const CHILD_FAILPOINT_TIMEOUT_MS = 30_000

async function waitForMarker(path: string, expected: string): Promise<string> {
  // vi.waitFor retries every callback throw, so terminal states RESOLVE out
  // of the retry loop (complete marker, or content that can no longer become
  // the expected marker) and only the still-in-progress states throw-to-retry.
  const content = await vi.waitFor(async () => {
    const current = await readFile(path, 'utf8').catch((error: unknown) => {
      if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error
      throw new Error(`crash child did not publish failpoint ${JSON.stringify(expected)} at ${path}`, { cause: error })
    })
    if (current === expected || !expected.startsWith(current)) return current
    throw new Error(`crash child has not finished publishing failpoint ${JSON.stringify(expected)}`)
  }, { interval: 10, timeout: CHILD_FAILPOINT_TIMEOUT_MS })
  if (content !== expected) {
    throw new Error(`crash child wrote unexpected failpoint ${JSON.stringify(content)}`)
  }
  return content
}

async function crashAt(mode: 'request' | 'tool' | 'nested'): Promise<{ root: string; markerText: string }> {
  const root = await mkdtemp(join(tmpdir(), `dsh-semantic-${mode}-`))
  roots.push(root)
  const marker = join(root, 'failpoint')
  // Keep the open-before-write window deterministic: readiness is marker content, not path existence.
  await writeFile(marker, '')
  const expectedMarker = mode === 'request' ? 'request-dispatched' : mode
  // The SIGKILL-at-failpoint choreography stays custom: the child must die
  // mid-write, so no timeout or graceful termination may reach it first.
  const child = execa(process.execPath, ['--import', tsxLoader, childScript, mode, root, marker], {
    cwd: repoRoot,
    env: { TSX_TSCONFIG_PATH: join(repoRoot, 'tsconfig.json') },
    stdin: 'ignore',
    stdout: 'ignore',
    reject: false,
  })
  try {
    const markerText = await waitForMarker(marker, expectedMarker)
    expect(child.kill('SIGKILL')).toBe(true)
    const exit = await child
    expect(exit.signal).toBe('SIGKILL')
    return { root, markerText }
  } catch (error: unknown) {
    child.kill('SIGKILL')
    throw new Error(`crash child failed: ${(await child).stderr}`, { cause: error })
  }
}

async function readStoredEvents(root: string): Promise<readonly SessionEvent[]> {
  const ctx = new Context()
  await ctx.plugin(SessionStore)
  await ctx.plugin(JsonlSessionPersistence, { root, compression: 'none' })
  try {
    const handle = await ctx.sessionPersistence.open(sessionId, 'read')
    try {
      const { events } = await handle.read()
      return events
    } finally {
      await handle.close()
    }
  } finally {
    await ctx.fiber.dispose()
  }
}

afterEach(async () => {
  await Promise.all(roots.splice(0).map(root => rm(root, { recursive: true, force: true })))
})

describe('semantic checkpoint hard-crash recovery', () => {
  it('persists the complete request before model dispatch', async () => {
    const crashed = await crashAt('request')
    expect(crashed.markerText).toBe('request-dispatched')
    const stored = await readStoredEvents(crashed.root)
    const events = [...stored, ...interruptedTurnClosers(stored)]
    expect(events.map(event => event.type)).toEqual([
      'agent/inbox/spliced', 'turn/start', 'agent/inbox/spliced',
      'step/start', 'system/message', 'user/message', 'request/header', 'request/context', 'step/end', 'turn/end',
    ])
    expect(events.at(-1)).toMatchObject({
      type: 'turn/end', data: { reason: { kind: 'interrupted' } },
    })
  })

  it.each(['tool', 'nested'] as const)('resumes twice without resending an unacknowledged %s write', async (mode) => {
    const { root } = await crashAt(mode)
    const ledger = join(root, 'failpoint')
    const stored = await readStoredEvents(root)
    expect(stored.at(-1)).toMatchObject({ type: 'tool/call', data: { callId: 'crash-call' } })
    for (let restart = 0; restart < 2; restart++) {
      const ctx = new Context()
      try {
        await mountAgentLoopTestDependencies(ctx)
        await ctx.plugin(AgentLoop, { agents: [] })
        await ctx.plugin(JsonlSessionPersistence, { root, compression: 'none' })
        await ctx.plugin(checkpointPolicy)
        registerWriteTools(ctx, nested => appendFile(ledger, nested ? 'nested' : 'tool'))
        const handle = await ctx.agents.resume({ resumeSessionId: sessionId })
        const events = handle.agent.session.snapshotEvents()
        expect(handle.agent.status).toBe('idle')
        expect(handle.agent.inbox.nextTurn).toHaveLength(0)
        expect(events.filter(event => event.type === 'tool/call')).toMatchObject([
          { data: { callId: 'crash-call', name: mode === 'nested' ? 'composite' : 'crash_tool' } },
        ])
        const results = events.filter(event => event.type === 'tool/result')
        expect(results).toMatchObject([{
          data: {
            error: { name: 'ToolOutcomeUnknownError', code: TOOL_OUTCOME_UNKNOWN },
            message: { source: { callId: 'crash-call' } },
          },
        }])
        const content = results[0]?.data.message.content[0]
        expect(content?.type === 'text' && content.text).toContain('Do not retry blindly.')
        await handle.dispose()
      } finally {
        await ctx.fiber.dispose()
      }
      expect(await readFile(ledger, 'utf8')).toBe(mode)
      const persisted = await readStoredEvents(root)
      expect(persisted.filter(event => event.type === 'tool/result')).toMatchObject([
        { data: { error: { code: TOOL_OUTCOME_UNKNOWN } } },
      ])
    }
  })
})
