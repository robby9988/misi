import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { once } from 'node:events'
import { createServer } from 'node:http'
import { createRequire } from 'node:module'
import { join, resolve } from 'node:path'
import { ReadableStream } from 'node:stream/web'
import { parseSse } from '../../../packages/llm/llm-deepseek/src/output/sse.ts'
import { translate } from '../../../packages/llm/llm-deepseek/src/output/translate.ts'
import { acquireLockHandleWin32, releaseLockHandleWin32 } from '../../../packages/session/session-persistence-jsonl/src/win32.ts'
import { scanZstdFrames, decompressZstdFrame } from '../../../packages/session/session-persistence-jsonl/src/zstd.ts'
import { SessionLogScanner } from '../../../packages/session/session-persistence-jsonl/src/format.ts'

const root = resolve(import.meta.dirname, '..')
const binary = resolve(root, 'lib/win32-x64/dsh_kernel_napi.node')
const api = createRequire(import.meta.url)(binary)
const model = 'test'
const start = { type: 'message_start', message: { usage: {
  input_tokens: 4, output_tokens: 1, cache_read_input_tokens: 2, cache_creation_input_tokens: 3,
} } }
const stop = { type: 'message_stop' }
const settle = stop_reason => ({ type: 'message_delta', delta: { stop_reason }, usage: { output_tokens: 8 } })
function block(index, content_block, ...deltas) {
  return [
    { type: 'content_block_start', index, content_block },
    ...deltas.map(delta => ({ type: 'content_block_delta', index, delta })),
    { type: 'content_block_stop', index },
  ]
}
const text = block(4, { type: 'text', text: '中' }, { type: 'text_delta', text: '文🌏' })
const thinking = block(1, { type: 'thinking', thinking: '' }, { type: 'thinking_delta', thinking: '想' },
  { type: 'signature_delta', signature: 'first' }, { type: 'signature_delta', signature: 'second' })
const tool = (...parts) => block(7, { type: 'tool_use', id: 'call', name: 'lookup', input: {} },
  ...parts.map(partial_json => ({ type: 'input_json_delta', partial_json })))
const cases = [
  ['unicode', [...text, settle('end_turn')]],
  ['thinking signature', [...thinking, ...text, settle('end_turn')]],
  ['tool json', [...tool('{"q":', '"中文"}'), settle('tool_use')]],
  ['usage', [...text, { type: 'message_delta', delta: {}, usage: { output_tokens: 5 } }, settle('stop_sequence')]],
  ['refusal', [...text, settle('refusal')], 'CONTENT_REFUSED'],
  ['invalid tool json', [...tool('{'), settle('tool_use')], 'INVALID_TOOL_ARGUMENTS'],
  ['max_tokens', [...tool('{'), settle('max_tokens')]],
  ['malformed JSON', [...text, '{'], 'MALFORMED_RESPONSE'],
]
for (const [name, events, expected = null] of cases) {
  const data = Buffer.from([start, ...events, stop].map(e =>
    'data: ' + (typeof e === 'string' ? e : JSON.stringify(e)) + '\r\n\r\n').join(''))
  for (const chunks of [[data], Array.from(data, byte => Buffer.of(byte))]) {
    const reference = { chunks: [], error: null }
    const body = new ReadableStream({ start(controller) {
      for (const chunk of chunks) controller.enqueue(chunk)
      controller.close()
    } })
    try {
      for await (const chunk of translate(parseSse(body, () => {}), model)) reference.chunks.push(chunk)
    } catch (error) {
      if (!error.code) throw error
      reference.error = error.code
    }
    assert.equal(reference.error, expected, name)
    assert.deepEqual(JSON.parse(api.translateDeepSeekSse(chunks, model)), JSON.parse(JSON.stringify(reference)), name)
  }
  console.log('SSE whole + single byte:', name, expected ?? 'ok')
}

const dir = mkdtempSync(join(root, 'target', 'Lock-多字节-'))
const path = join(dir, 'session.v4.jsonl.zstd')
function write() {
  return execFileSync(process.execPath, ['-e', String.raw`
    const api = require(process.argv[1])
    try {
      api.writeSessionForTest(process.argv[2])
      process.stdout.write('written')
    } catch (error) {
      if (!error.message.includes('session busy')) throw error
      process.stdout.write('busy')
    }
  `, binary, dir], { encoding: 'utf8', timeout: 10000 })
}
try {
  const lock = await acquireLockHandleWin32(join(dir, 'session.lock'))
  try {
    assert.equal(write(), 'busy')
    assert.equal(existsSync(path), false)
  } finally {
    await releaseLockHandleWin32(lock)
  }
  assert.equal(write(), 'written')
  const source = readFileSync(path)
  const { frames, tornStart } = scanZstdFrames(source)
  assert.equal(tornStart, undefined)
  assert.equal(frames.length, 3)
  const rows = [
    { type: 'session', version: 4, id: 'stage35a', cwd: dir, createdAt: 1, isSeeded: false, delegationDepth: 0 },
    { type: 'turn/start', seq: 0, time: 2, data: { turn: 1 } },
    { type: 'turn/end', seq: 1, time: 3, data: { turn: 1, reason: { kind: 'interrupted' } } },
  ]
  const decoded = await Promise.all(frames.map(({ start, end }) => {
    assert.equal(source[start + 4] & 4, 4)
    return decompressZstdFrame(source.subarray(start, end))
  }))
  const bytes = Buffer.concat(decoded)
  const scanner = new SessionLogScanner(decoded[0], 'strict')
  for (const chunk of decoded.slice(1)) scanner.write(chunk)
  assert.deepEqual(scanner.finish().events, rows.slice(1))
  assert.equal(bytes.at(-1), 10)
  assert.deepEqual(bytes.toString().trimEnd().split('\n').map(line => JSON.parse(line)), rows)
  assert.deepEqual(bytes, api.decodeFrames(source).bytes)
  assert.deepEqual(JSON.parse(api.readSessionSnapshot(path)).events, rows.slice(1))
  assert.deepEqual(JSON.parse(api.readSessionTailIndexed(path, null, 1)).events, rows.slice(-1))
  console.log('Node lock blocked Rust child, release allowed publication, 3 checksummed frames and 3 rows verified')
} finally {
  rmSync(dir, { recursive: true, force: true })
}

// Exercise the shipped DLL from a foreign caller, with a separate Node lock contender.
const sessionPackage = new URL('../../../packages/session/session-persistence-jsonl/', import.meta.url)
const koffi = createRequire(new URL('package.json', sessionPackage))('koffi')
const dll = koffi.load(resolve(root, '../../apps/desktop-winui/lib/native/win32-x64/dsh_kernel.dll'))
assert.equal(dll.func('uint32_t dsh_kernel_abi_version()')(), 3)
const buffer = koffi.struct('DshKernelBuffer', { ptr: 'void *', len: 'size_t', cap: 'size_t' })
const free = dll.func('dsh_kernel_free_buffer', 'void', [buffer])
const begin = dll.func('int dsh_kernel_chat_start(const uint8_t *, size_t, _Out_ uint64_t *, _Out_ DshKernelBuffer *)')
const poll = dll.func('int dsh_kernel_chat_poll(uint64_t, uint32_t, uint32_t, _Out_ DshKernelBuffer *, _Out_ DshKernelBuffer *)')
const cancel = dll.func('int dsh_kernel_chat_cancel(uint64_t)')
const close = dll.func('int dsh_kernel_chat_close(uint64_t)')
const server = createServer()
const sessionDir = mkdtempSync(join(root, 'target', 'chat-'))
const handle = [0]
const allCommitted = []
async function verifyTurn() {
  const frames = []
  for (let i = 0; i < 20; i++) {
    const out = {}
    assert.equal(poll(handle[0], 32, 500, out, {}), 0)
    try {
      const batch = JSON.parse(Buffer.from(koffi.view(out.ptr, out.len)).toString())
      frames.push(...batch.frames)
      if (batch.done) break
    } finally {
      free(out)
    }
  }
  assert.equal(frames.at(-1).reason.kind, 'completed')
  assert.equal(close(handle[0]), 0)
  assert.equal(cancel(handle[0]), -4)
  assert.equal(close(handle[0]), -4)
  handle[0] = 0
  const lock = await acquireLockHandleWin32(join(sessionDir, 'session.lock'))
  await releaseLockHandleWin32(lock)
  const file = join(sessionDir, 'session.v4.jsonl.zstd')
  const source = readFileSync(file)
  const parts = await Promise.all(scanZstdFrames(source).frames.map(({ start, end }) =>
    decompressZstdFrame(source.subarray(start, end))))
  const scanner = new SessionLogScanner(parts[0], 'strict')
  for (const part of parts.slice(1)) scanner.write(part)
  const events = scanner.finish().events
  const committed = frames.filter(f => f.type === 'event-committed').map(f => f.event)
  allCommitted.push(...committed)
  assert.deepEqual(events, allCommitted)
  assert.deepEqual(JSON.parse(api.readSessionTailIndexed(file, sessionDir, 120)).events, events)
  return committed
}
try {
  server.listen(0, '127.0.0.1')
  await once(server, 'listening')
  const incoming = once(server, 'request', { signal: AbortSignal.timeout(10000) })
  const request = Buffer.from(JSON.stringify({ sessionDir, sessionId: 'chat', apiKey: 'mock', input: '你好',
    baseUrl: 'http://127.0.0.1:' + server.address().port, model }))
  assert.equal(begin(request, request.length, handle, {}), 0)
  const [req, res] = await incoming
  req.resume()
  assert.equal(req.url, '/v1/messages')
  const contender = `
    import { acquireLockHandleWin32, releaseLockHandleWin32 } from '${new URL('src/win32.ts', sessionPackage)}'
    try {
      const lock = await acquireLockHandleWin32(process.argv[1])
      await releaseLockHandleWin32(lock)
      throw Error('expected Rust lease')
    } catch (error) {
      if (error.win32Code !== 32) throw error
    }
  `
  execFileSync(process.execPath, ['--import', 'tsx/esm', '--input-type=module', '-e', contender,
    join(sessionDir, 'session.lock')], { timeout: 10000 })
  res.writeHead(200, { 'content-type': 'text/event-stream' })
  res.end([start, ...thinking, ...text, settle('end_turn'), stop].map(e => 'data: ' + JSON.stringify(e) + '\n\n').join(''))
  await verifyTurn()
  console.log('ABI 3 DLL held lease against Node child, completed loopback chat, TS restored committed events')

  const cwd = mkdtempSync(join(sessionDir, 'workspace-'))
  writeFileSync(join(cwd, 'demo.rs'), 'first\nneedle\n')
  const calls = [
    ['list_dir', {}], ['grep', { pattern: 'needle' }],
    ['read', { file_path: 'demo.rs' }], ['read', { file_path: '../outside' }],
  ]
  const options = Buffer.from(JSON.stringify({ ...JSON.parse(request), cwd, enableReadOnlyTools: true,
    maxSteps: 2, systemPrompt: '检查工作区' }))
  const nextRequest = () => once(server, 'request', { signal: AbortSignal.timeout(10000) })
  let pending = nextRequest()
  assert.equal(begin(options, options.length, handle, {}), 0)
  for (let step = 1; step <= 2; step++) {
    const [req, res] = await pending
    let body = ''
    for await (const chunk of req.setEncoding('utf8')) body += chunk
    const { tools, system, messages } = JSON.parse(body)
    assert.deepEqual(tools.map(tool => tool.name), ['read', 'list_dir', 'grep'])
    assert.equal(system, '检查工作区')
    const events = [start]
    if (step === 1) {
      pending = nextRequest()
      calls.forEach(([name, args], index) => events.push(...block(index,
        { type: 'tool_use', id: String(index), name, input: {} },
        { type: 'input_json_delta', partial_json: JSON.stringify(args) })))
      events.push(settle('tool_use'))
    } else {
      const results = messages.at(-1).content
      assert.deepEqual(results.map(r => r.is_error), [false, false, false, true])
      assert.match(results[0].content[0].text, /demo\.rs/)
      assert.match(results[1].content[0].text, /Line 2: needle/)
      assert.match(results[2].content[0].text, /2\tneedle/)
      assert.match(results[3].content[0].text, /outside the workspace/)
      events.push(...block(0, { type: 'text', text: '已找到目标。' }), settle('end_turn'))
    }
    res.writeHead(200, { 'content-type': 'text/event-stream' })
    res.end([...events, stop].map(e => 'data: ' + JSON.stringify(e) + '\n\n').join(''))
  }
  const committed = await verifyTurn()
  assert.equal(committed.filter(e => e.type === 'tool/result').length, 4)
  console.log('ABI 3 two-step workspace loop, TS strict scanner and indexed reader restored', committed.length, 'events')
} finally {
  if (handle[0]) close(handle[0])
  server.closeAllConnections()
  server.close()
  rmSync(sessionDir, { recursive: true, force: true })
}
