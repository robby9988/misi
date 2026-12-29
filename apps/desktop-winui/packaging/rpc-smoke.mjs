/** Exercise authenticated RPC from an isolated install without logging credentials or response data. */
import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { randomBytes, randomUUID } from 'node:crypto'
import { once } from 'node:events'
import { readFile } from 'node:fs/promises'
import { createServer } from 'node:http'
import { join } from 'node:path'
import { createInterface } from 'node:readline'

const [root, data, fixture] = process.argv.slice(2)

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
  type: 'start', secret, repoRoot: root, runtimeDir: join(root, 'dsh'),
  primaryRuntime: join(root, 'runtime', 'primary-runtime'),
  profileDir: join(data, 'profile'), homeDir: join(data, 'home'),
}) + '\n')

let ready = false
try {
  for await (const line of messages) {
    const event = JSON.parse(line)
    if (event.type === 'starting') continue
    assert.equal(event.type, 'ready')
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
      assert.equal(response.status, 200)
      const { result } = await response.json()
      assert.equal(result.ok, true, method)
      return result.value
    }
    assert.ok(await request('session/list', { _request: {} }) != null)
    assert.ok(Array.isArray(await request('remoteConnection/browserSessions', {})))
    const bundles = await request('pluginManager/listBundles', {})
    assert.ok(Array.isArray(bundles) && bundles.length > 0)
    const { sessionId } = await request('session/create', { request: { cwd: data } })
    await request('goals/get', { agentId: sessionId })
    assert.ok(Array.isArray(await request('skillMarket/listSources', {})))
    assert.ok(Array.isArray(await request('skillManager/list', { request: {} })))
    const status = await request('remoteConnection/status', { id: null })
    assert.equal(typeof status.loginUrlAllowed, 'boolean')
    const pending = await request('remoteConnection/pairingRequests', {})
    assert.ok(Array.isArray(pending.requests) && pending.pollIntervalMs > 0)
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
  if (ready) assert.equal(code, 0)
}
assert.ok(ready)
