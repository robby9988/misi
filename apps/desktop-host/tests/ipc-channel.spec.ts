/** Parent IPC channel over newline-delimited JSON stdio (`--stdio-ipc`) and Node IPC fallback. */

import { spawn } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { PassThrough } from 'node:stream'
import { Context } from '@deepseek-ai/cordis'
import { describe, expect, it, onTestFinished, vi } from 'vitest'
import { DesktopAuthenticationEnd, receiveDesktopSecret } from '../src/authentication.ts'
import { createStdioIpcChannel, hasStdioIpcFlag } from '../src/ipc-channel.ts'
import * as sharedTexture from '../src/shared-texture.ts'

/** Collect newline-delimited JSON objects written to a stream. */
function captureNdjson(stream: PassThrough): unknown[] {
  const received: unknown[] = []
  let buffer = ''
  stream.setEncoding('utf8')
  stream.on('data', (chunk: string) => {
    buffer += chunk
    let newline = buffer.indexOf('\n')
    while (newline >= 0) {
      const line = buffer.slice(0, newline).trim()
      buffer = buffer.slice(newline + 1)
      if (line.length > 0) received.push(JSON.parse(line))
      newline = buffer.indexOf('\n')
    }
  })
  return received
}

describe('hasStdioIpcFlag', () => {
  it('detects --stdio-ipc before an argument terminator only', () => {
    expect(hasStdioIpcFlag(['/runtime', '/profile', '', '--stdio-ipc'])).toBe(true)
    expect(hasStdioIpcFlag(['--stdio-ipc', '/runtime', '/profile', ''])).toBe(true)
    expect(hasStdioIpcFlag(['/runtime', '/profile', ''])).toBe(false)
    expect(hasStdioIpcFlag(['/runtime', '--', '--stdio-ipc'])).toBe(false)
  })
})

describe('StdioIpcChannel', () => {
  it('exchanges NDJSON messages, tolerates blank or malformed lines, and emits disconnect once', async () => {
    const input = new PassThrough()
    const output = new PassThrough()
    const written = captureNdjson(output)
    const channel = createStdioIpcChannel({ input, output, redirectConsole: false })
    onTestFinished(() => { channel.disconnect() })

    const incoming: unknown[] = []
    let disconnects = 0
    channel.on('message', (message) => { incoming.push(message) })
    channel.on('disconnect', () => { disconnects += 1 })

    expect(channel.connected).toBe(true)
    await new Promise<void>((resolve, reject) => {
      channel.send({ type: 'starting', runId: 'run-1' }, (error) => {
        if (error === null) resolve()
        else reject(error)
      })
    })
    expect(written).toEqual([{ type: 'starting', runId: 'run-1' }])

    const errorSpy = vi.spyOn(console, 'error').mockImplementation(() => {})
    onTestFinished(() => { errorSpy.mockRestore() })

    input.write('\n  \r\n{"type":"ping","n":1}\r\nnot-json\n{"type":"pong",')
    input.write('"n":2}\n')
    await vi.waitFor(() => { expect(incoming).toHaveLength(2) })
    expect(incoming).toEqual([{ type: 'ping', n: 1 }, { type: 'pong', n: 2 }])
    expect(errorSpy).toHaveBeenCalledOnce()

    // Closing stdin flushes trailing messages before emitting disconnect once.
    input.end('{"type":"shutdown"}\n')
    await vi.waitFor(() => { expect(disconnects).toBe(1) })
    expect(incoming).toEqual([{ type: 'ping', n: 1 }, { type: 'pong', n: 2 }, { type: 'shutdown' }])
    expect(channel.connected).toBe(false)

    channel.disconnect()
    expect(disconnects).toBe(1)

    const sendError = await new Promise<Error | null>((resolve) => {
      expect(channel.send({ type: 'after-close' }, resolve)).toBe(false)
    })
    expect(sendError).toBeInstanceOf(Error)
  })

  it('completes desktop authentication and shutdown over stdio NDJSON', async () => {
    const input = new PassThrough()
    const output = new PassThrough()
    const written = captureNdjson(output)
    const channel = createStdioIpcChannel({ input, output, redirectConsole: false })
    onTestFinished(() => { channel.disconnect() })

    const secret = randomBytes(32).toString('base64url')
    const auth = receiveDesktopSecret(channel)
    onTestFinished(() => { auth.dispose() })

    channel.send({ type: 'starting', runId: 'run-auth' })
    expect(written).toEqual([{ type: 'starting', runId: 'run-auth' }])

    input.write(`${JSON.stringify({ type: 'desktop-auth', secret })}\n`)
    expect(await auth.secret).toBe(secret)
    expect(auth.signal.aborted).toBe(false)

    input.end(`${JSON.stringify({ type: 'shutdown' })}\n`)
    await vi.waitFor(() => { expect(auth.signal.aborted).toBe(true) })
    expect(auth.signal.reason).toBeInstanceOf(DesktopAuthenticationEnd)
    expect(auth.signal.reason).toMatchObject({ kind: 'shutdown' })
  })

  it('routes shared-texture capabilities and adapter-luid queries over stdio NDJSON', async () => {
    const input = new PassThrough()
    const output = new PassThrough()
    const written = captureNdjson(output)
    const channel = createStdioIpcChannel({ input, output, redirectConsole: false })
    const ctx = new Context()
    onTestFinished(async () => {
      await ctx.fiber.dispose()
      channel.disconnect()
    })

    await ctx.plugin(sharedTexture, { channel }).await()
    const claim = ctx.get('sharedTexture')!.claim()
    onTestFinished(() => { claim.release() })

    const capabilitiesPending = claim.capabilities(5_000)
    await vi.waitFor(() => { expect(written).toHaveLength(1) })
    expect(written[0]).toEqual({ type: 'shared-texture', requestId: 1, request: { op: 'capabilities' } })

    input.write(`${JSON.stringify({
      type: 'shared-texture',
      requestId: 1,
      value: { supported: false, pid: 1234, reason: 'WinUI uses page previews' },
    })}\n`)
    await expect(capabilitiesPending).resolves.toStrictEqual({
      supported: false,
      reason: 'WinUI uses page previews',
    })

    if (process.platform === 'win32') {
      const adapterPending = claim.adapterLuid(5_000)
      await vi.waitFor(() => { expect(written).toHaveLength(2) })
      expect(written[1]).toEqual({ type: 'shared-texture', requestId: 2, request: { op: 'adapter-luid', timeoutMs: 5_000 } })
      input.write(`${JSON.stringify({ type: 'shared-texture', requestId: 2, value: '0:1a2b' })}\n`)
      await expect(adapterPending).resolves.toBe('0:1a2b')
    }
  })

  it('redirects console.log and console.info to stderr when redirectConsole is enabled', () => {
    const originalLog = console.log
    const originalInfo = console.info
    const originalDebug = console.debug
    const errorSpy = vi.spyOn(console, 'error').mockImplementation(() => {})
    const input = new PassThrough()
    const output = new PassThrough()
    const written = captureNdjson(output)
    const channel = createStdioIpcChannel({ input, output, redirectConsole: true })
    onTestFinished(() => {
      channel.disconnect()
      console.log = originalLog
      console.info = originalInfo
      console.debug = originalDebug
      errorSpy.mockRestore()
    })

    console.log('diagnostic log')
    console.info('diagnostic info')
    channel.send({ type: 'ready', url: 'http://127.0.0.1:4321/' })

    expect(errorSpy).toHaveBeenCalledTimes(2)
    expect(written).toEqual([{ type: 'ready', url: 'http://127.0.0.1:4321/' }])
  })

  it('keeps real process.stdout pure NDJSON while redirecting console.log and stdout writes to stderr', async () => {
    const channelModule = new URL('../src/ipc-channel.ts', import.meta.url).href
    const tsxLoader = import.meta.resolve('tsx/esm')
    const script = `
      import { createParentIpcChannel } from ${JSON.stringify(channelModule)}
      const channel = createParentIpcChannel(process.argv.slice(1))
      console.log('noise-log')
      console.info('noise-info')
      process.stdout.write('noise-raw-stdout\\n')
      channel.send({ type: 'starting', runId: 'child-run' })
      channel.on('message', (msg) => {
        if (msg && typeof msg === 'object' && 'type' in msg && msg.type === 'shutdown') {
          channel.send({ type: 'shutdown-complete' }, () => {
            channel.disconnect()
          })
        }
      })
    `
    const child = spawn(
      process.execPath,
      ['--import', tsxLoader, '--input-type=module', '-e', script, '--', '--stdio-ipc'],
      { stdio: ['pipe', 'pipe', 'pipe'] },
    )
    onTestFinished(() => { if (child.exitCode === null) child.kill('SIGKILL') })

    const stdoutLines: unknown[] = []
    let stdoutBuf = ''
    let stderr = ''
    child.stdout.setEncoding('utf8').on('data', (chunk: string) => {
      stdoutBuf += chunk
      let nl = stdoutBuf.indexOf('\n')
      while (nl >= 0) {
        const line = stdoutBuf.slice(0, nl).trim()
        stdoutBuf = stdoutBuf.slice(nl + 1)
        if (line.length > 0) stdoutLines.push(JSON.parse(line))
        nl = stdoutBuf.indexOf('\n')
      }
    })
    child.stderr.setEncoding('utf8').on('data', (chunk: string) => { stderr += chunk })

    await vi.waitFor(() => { expect(stdoutLines, stderr).toEqual([{ type: 'starting', runId: 'child-run' }]) }, { timeout: 10_000 })
    child.stdin.end(`${JSON.stringify({ type: 'shutdown' })}\n`)
    const exitCode = await new Promise<number | null>(resolve => child.once('exit', resolve))

    expect(exitCode, stderr).toBe(0)
    expect(stdoutLines).toEqual([{ type: 'starting', runId: 'child-run' }, { type: 'shutdown-complete' }])
    expect(stderr).toContain('noise-log')
    expect(stderr).toContain('noise-info')
    expect(stderr).toContain('noise-raw-stdout')
  }, 15_000)
})
