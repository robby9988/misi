/** Exercise authenticated RPC from an isolated install without logging credentials or response data. */
import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { randomBytes, randomUUID } from 'node:crypto'
import { once } from 'node:events'
import { createRequire } from 'node:module'
import { tmpdir } from 'node:os'
import { mkdtemp, readFile, rm } from 'node:fs/promises'
import { createServer } from 'node:http'
import { join, resolve } from 'node:path'
import { createInterface } from 'node:readline'

const [installed, directory, fixture] = process.argv.slice(2)
const repoRoot = resolve(import.meta.dirname, '../../..')
const root = installed ?? resolve(import.meta.dirname, '..')
const data = directory ?? await mkdtemp(join(tmpdir(), 'winui-rpc-'))

async function checkStream(url, cookie, request, agentId) {
  const host = installed
    ? join(root, 'dsh/node_modules/@deepseek-ai/dsh-desktop-host')
    : join(repoRoot, 'apps/desktop-host')
  const WebSocket = createRequire(join(host, 'package.json'))('ws')
  const endpoint = new URL('/api/remote.mux', url)
  endpoint.protocol = 'ws:'
  const socket = new WebSocket(endpoint, { headers: { Cookie: cookie } })
  const signal = AbortSignal.timeout(15000)
  try {
    await once(socket, 'open', { signal })
    const streamId = randomUUID().replaceAll('-', '')
    const frame = once(socket, 'message', { signal })
    socket.send(JSON.stringify({ type: 'open', endpoint: '$events', streamId, payload: { args: {} } }))
    const [bytes] = await frame
    const item = JSON.parse(bytes.toString())
    assert.equal(item.streamId, streamId)
    assert.equal(item.type, 'item')
    assert.equal(item.value.type, 'ready')
    await request('$events/result', {
      clientId: item.value.clientId, eventId: randomUUID(),
      outcome: { kind: 'result', value: { answers: [{ id: 'q1', selected: ['A'] }] } },
    })
    const waitId = randomUUID().replaceAll('-', '')
    const ended = once(socket, 'message', { signal })
    socket.send(JSON.stringify({
      type: 'open', endpoint: 'userQuestions/attachWait', streamId: waitId,
      payload: { args: { agentId, callId: 'missing' } },
    }))
    const [endBytes] = await ended
    const end = JSON.parse(endBytes.toString())
    assert.equal(end.streamId, waitId)
    assert.equal(end.type, 'end')
    socket.send(JSON.stringify({ type: 'cancel', streamId }))
  } finally {
    socket.terminate()
  }
}

async function checkInstallation(request) {
  const bytes = await readFile(fixture)
  const server = createServer((_req, res) => {
    res.writeHead(200, { 'Content-Type': 'application/octet-stream', 'Content-Length': bytes.length })
    res.end(bytes)
  })
  server.listen(0, '127.0.0.1')
  await once(server, 'listening')
  try {
    const name = 'desktop-native-ext-fixture'
    const spec = `http://127.0.0.1:${server.address().port}/${name}-1.0.0.tgz`
    const inspection = await request('pluginManager/inspect', { spec })
    assert.equal(inspection.status, 'accepted')
    const change = await request('pluginManager/installBundle', {
      spec, options: { enabled: true, saveExact: false, requestId: randomUUID().replaceAll('-', '') },
    })
    assert.ok(['applied', 'restart-required'].includes(change.application), change.application)
    const bundles = await request('pluginManager/listBundles', {})
    assert.ok(bundles.some(bundle => bundle.name === name && bundle.installed && bundle.enabled))
  } finally {
    server.close()
  }
}
const secret = randomBytes(32).toString('base64url')
const bridge = spawn(process.execPath, [join(root, 'host-bridge', 'launcher.mjs')], {
  cwd: root,
  stdio: ['pipe', 'pipe', 'ignore'],
})
const exited = once(bridge, 'exit')
const messages = createInterface({ input: bridge.stdout })
bridge.stdin.write(JSON.stringify({
  type: 'start', secret, repoRoot: installed ?? repoRoot,
  ...(installed && { runtimeDir: join(root, 'dsh'), primaryRuntime: join(root, 'runtime', 'primary-runtime') }),
  profileDir: join(data, 'profile'), homeDir: join(data, 'home'),
}) + '\n')

let ready = false
try {
  for await (const line of messages) {
    const event = JSON.parse(line)
    if (event.type === 'starting') continue
    assert.equal(event.type, 'ready', event.message ?? event.type)
    const url = new URL(event.url)
    assert.equal(url.hostname, '127.0.0.1')
    const request = async (method, args) => {
      const response = await fetch(new URL('/api/' + method, url), {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', Cookie: 'dsh-desktop-session=' + secret },
        body: JSON.stringify({
          type: 'client-request', method, rpcId: randomUUID(),
          payload: { args },
        }),
        redirect: 'error',
      })
      assert.equal(response.status, 200, method)
      const { result } = await response.json()
      assert.equal(result.ok, true, method)
      return result.value
    }
    assert.ok(await request('session/list', { _request: {} }) != null)
    const settings = await request('settings/describe', {})
    for (const ns of ['ui-theme', 'locale']) {
      assert.ok(settings.namespaces.some(entry => entry.ns === ns && entry.value), ns)
    }
    const bundles = await request('pluginManager/listBundles', {})
    assert.ok(Array.isArray(bundles) && bundles.length > 0)
    const { sessionId } = await request('session/create', { request: { cwd: data } })
    await checkStream(url, 'dsh-desktop-session=' + secret, request, sessionId)
    const projections = await request('session/projections', { request: { sessionId } })
    assert.deepEqual(projections.values.userQuestions.active, [])
    assert.equal(await request('userQuestions/answer', {
      agentId: sessionId, callId: 'missing', answer: { answers: [{ id: 'q1', selected: ['A'] }] },
    }), false)
    await request('goals/get', { agentId: sessionId })
    assert.ok(Array.isArray(await request('skillMarket/listSources', {})))
    assert.ok(Array.isArray(await request('skillManager/list', { request: {} })))
    const memory = await request('commands/execute', { agentId: sessionId, line: '/memory entries', submittedAttachments: [] })
    assert.equal(memory.result.kind, 'success')
    assert.ok(Array.isArray(JSON.parse(memory.result.text)))
    if (fixture) await checkInstallation(request)
    ready = true
    break
  }
} finally {
  bridge.stdin.end('{"type":"shutdown"}\n')
  const [code] = await exited
  if (!directory) await rm(data, { recursive: true, force: true })
  if (ready) assert.equal(code, 0)
}
assert.ok(ready)
