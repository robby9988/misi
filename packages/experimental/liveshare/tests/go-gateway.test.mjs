/** Built Host and child process integration against synthetic loopback Relays. */
import assert from 'node:assert/strict'
import { spawn as nodeSpawn } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { once } from 'node:events'
import { copyFile, mkdir, mkdtemp, readdir, readFile, rm } from 'node:fs/promises'
import { createServer } from 'node:http'
import { join } from 'node:path'
import test from 'node:test'
import { setTimeout as delay } from 'node:timers/promises'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { WebSocketServer } from 'ws'
import { Context } from '@deepseek-ai/cordis'
import * as protocol from '@deepseek-ai/dsh-experimental-liveshare-protocol'
import { GoTunnelWorker as TunnelWorker, spawn as goSpawn } from '../gateway-go/transport.mjs'
import { gatewayWorkerCommand } from '../lib/types/host/tunnel-supervision.js'
import { mountShareHost } from '../lib/types/host/share-host.js'

const pkg = fileURLToPath(new URL('../', import.meta.url))
const build = join(pkg, '.dsh-build', 'gateway-go')
const cli = join(build, process.platform === 'win32' ? 'gateway.exe' : 'gateway')
const actor = { providerId: 'local', tenantId: 'relay', subjectId: 'reader' }
const access = {
  type: 'share-access-state', version: 7, accessMode: 'selected',
  allowedSubjectIds: [actor.subjectId, '读者'], sessionMode: 'view',
}
const share = (shareId, relay) => ({
  shareId, relay, sessionId: 'session-' + shareId, sessionTitle: 'Example', ownerDisplayName: 'Owner',
  accessMode: 'open', allowedSubjectIds: [], sessionMode: 'write', allowsFork: true,
  expiresAt: '2032-02-03T04:05:06Z', gatewayToken: 'fixture', ownerCredential: 'synthetic',
})
const request = (id, shareId) => ({
  type: 'share-rpc', id, actor, body: { op: 'call', path: '/api/session/page', body: { id, shareId } },
})

const options = { timeout: 30000 }
const loopback = '127.0.0.1'
function queue() {
  const values = []
  const waiters = []
  return {
    push(value) {
      if (waiters.length) waiters.shift().resolve(value)
      else values.push(value)
    },
    async next() {
      if (values.length) return values.shift()
      const pending = Promise.withResolvers()
      const timer = setTimeout(() => pending.reject(Error('Missing event')), 10000)
      waiters.push(pending)
      try { return await pending.promise } finally { clearTimeout(timer) }
    },
  }
}

async function relay(t) {
  const server = new WebSocketServer({ host: loopback, port: 0, perMessageDeflate: false, maxPayload: 2 << 20 })
  const connections = queue()
  const sockets = new Set()
  t.after(async () => {
    for (const socket of sockets) socket.terminate()
    await new Promise(resolve => server.close(resolve))
  })
  await once(server, 'listening')
  const url = 'http://' + loopback + ':' + server.address().port
  server.on('connection', (socket, req) => {
    sockets.add(socket)
    socket.once('close', () => sockets.delete(socket))
    const received = queue()
    socket.on('message', bytes => received.push(protocol.parseGatewayFrame(bytes.toString())))
    connections.push({
      socket, received, query: new URL(req.url, url).searchParams,
      send: obj => socket.send(JSON.stringify(obj)),
      closed: once(socket, 'close'),
    })
  })
  return { url, connections }
}

// Exercise the shipped entry and worker together without the local experiment.
async function nodeGateway(t) {
  const dir = await mkdtemp(join(build, 'node-only-'))
  t.after(() => rm(dir, { recursive: true, force: true, maxRetries: 10, retryDelay: 100 }))
  const lib = join(dir, 'lib')
  await mkdir(join(lib, 'owner-gateway'), { recursive: true })
  const chunks = (await readdir(join(pkg, 'lib'))).filter(file => /^retry-backoff-.*\.js$/.test(file))
  for (const file of ['index.js', 'owner-gateway/cli.js', ...chunks]) {
    await copyFile(join(pkg, 'lib', file), join(lib, file))
  }
  const entry = pathToFileURL(join(lib, 'index.js'))
  await import(entry)
  const command = gatewayWorkerCommand(entry.href)
  assert.equal(command.executable, process.execPath)
  return nodeSpawn(command.executable, command.args, { env: {}, stdio: ['ignore', 'ignore', 'ignore', 'ipc'] })
}

async function start(t, kind, secure = false) {
  const events = queue()
  const child = kind === 'node'
    ? await nodeGateway(t)
    : goSpawn(cli, [], { env: {}, secure })
  const closed = once(child, 'close')
  const exited = once(child, 'exit')
  const send = command => child.send(command)
  let requested = false
  async function stop() {
    if (!requested && child.connected) send({ type: 'shutdown' })
    requested = true
    const timer = setTimeout(() => child.kill('SIGKILL'), 3000)
    try {
      await closed
      assert.deepEqual(await exited, [0, null])
    } finally { clearTimeout(timer) }
  }
  t.after(stop)
  child.stderr?.resume()
  child.on('message', value => events.push(protocol.parseTunnelWorkerEvent(value)))
  async function event(type) {
    const e = await events.next()
    assert(e)
    if (type !== undefined) assert.equal(e.type, type)
    return e
  }
  await event('ready')
  function add(spec, registrationToken = randomUUID()) {
    send({ type: 'add-share', registrationToken, share: spec })
    return registrationToken
  }
  function reply(req, body, overrides) {
    send({ type: 'share-rpc-response', id: req.id, registrationToken: req.registrationToken,
      shareId: req.shareId, token: req.token, status: 200, body, ...overrides })
  }
  return { child, event, add, send, reply, stop }
}

const corpus = async name => JSON.parse(await readFile(join(pkg, '../liveshare-protocol/tests/frames/unknown', 'relay-to-gateway--' + name + '.json'), 'utf8'))

for (const kind of ['node', 'go']) {
  test(kind + ' validates identity, duplicate ids, cancellation, replacement and replay', options, async t => {
    const { url, connections } = await relay(t)
    const { add, send, reply, event, stop } = await start(t, kind)
    const spec = share('one', url)
    const token = add(spec)
    add(spec, token)
    const first = await connections.next()
    assert((await event('share-connected')).registrationToken === token)
    for (const name of ['id-not-a-positive-integer', 'future-frame-type', 'share-rpc-without-actor']) {
      const { frame, refusal } = await corpus(name)
      first.send(frame)
      if (refusal) assert.deepEqual(await first.received.next(), { type: 'share-rpc-res', id: frame.id, ...refusal })
    }
    first.send(access)
    first.send({ ...access, version: access.version - 1, sessionMode: 'write' })
    first.send({ ...access, version: access.version + 1, allowedSubjectIds: [''] })
    assert.equal((await event('share-access-state')).version, access.version)
    const body = { type: 'share-rpc', id: 1, actor, body: { actor: { subjectId: 'wrong' }, marker: '界' } }
    first.send(body)
    const stale = await event('share-rpc-request')
    assert.equal(stale.actor.subjectId, actor.subjectId)
    assert.deepEqual(stale.body, body.body)
    first.send(body)
    assert((await event('share-rpc-cancel')).token === stale.token)
    const live = await event('share-rpc-request')
    assert(live.token !== stale.token)
    reply(stale, 'stale')
    reply(live, 'registration', { registrationToken: randomUUID() })
    reply(live, 'wrong-id', { id: 2 })
    reply(live, 'wrong-share', { shareId: 'other' })
    reply(live, 'status', { status: 600 })
    reply(live, 'ok')
    assert.deepEqual(await first.received.next(), { type: 'share-rpc-res', id: 1, status: 200, body: 'ok' })
    first.send(body)
    const cancel = await event('share-rpc-request')
    first.send({ type: 'share-rpc-cancel', id: 1 })
    assert((await event('share-rpc-cancel')).token === cancel.token)
    reply(cancel, 'cancelled')
    first.send(body)
    const lost = await event('share-rpc-request')
    first.socket.terminate()
    assert((await event('share-rpc-cancel')).token === lost.token)
    await event('share-closed')
    const second = await connections.next()
    assert((await event('share-connected')).registrationToken === token)
    assert.equal(second.query.get('sessionMode'), 'view')
    assert.equal(second.query.has('allowsFork'), false)
    assert.equal(second.query.has('expiresAt'), false)
    assert.deepEqual(second.query.getAll('allowedSubjectId'), access.allowedSubjectIds)
    second.send({ ...access, version: 0 })
    assert.equal((await event('share-access-state')).version, 0)
    second.send(body)
    const beforeReplace = await event('share-rpc-request')
    reply(lost, 'lost')
    const next = add(spec)
    assert((await event('share-rpc-cancel')).token === beforeReplace.token)
    const third = await connections.next()
    assert((await event('share-connected')).registrationToken === next)
    assert.equal((await second.closed)[0], 1000)
    third.send(body)
    const fresh = await event('share-rpc-request')
    reply(beforeReplace, 'previous')
    reply(lost, 'old socket')
    reply(fresh, 'replaced')
    assert.equal((await third.received.next()).body, 'replaced')
    third.send(body)
    const removed = await event('share-rpc-request')
    send({ type: 'remove-share', shareId: spec.shareId })
    assert((await event('share-rpc-cancel')).token === removed.token)
    assert.equal((await third.closed)[0], 1000)
    await stop()
  })

  test(kind + ' retries transient refusal and stops on 426', options, async t => {
    let attempts = 0
    const server = createServer((_req, res) => {
      res.writeHead(++attempts === 1 ? 503 : 426)
      res.end()
    })
    server.listen(0, loopback)
    t.after(async () => {
      server.closeAllConnections()
      await new Promise(resolve => server.close(resolve))
    })
    await once(server, 'listening')
    const { add, event, stop } = await start(t, kind)
    add(share('retry', 'http://' + loopback + ':' + server.address().port))
    assert.match((await event('share-error')).message, /503/)
    await event('share-closed')
    assert.match((await event('share-error')).message, /426/)
    const end = await event('share-error')
    assert.equal(end.reconnectStopped, true)
    await stop()
    assert.equal(attempts, 2)
  })
}

test('Go cancels a full socket while another still completes', options, async t => {
  const { url, connections } = await relay(t)
  const { add, event, reply } = await start(t, 'go')
  add(share('flood', url))
  const flood = await connections.next()
  await event('share-connected')
  add(share('ok', url))
  const live = await connections.next()
  await event('share-connected')
  for (let id = 1; id <= 257; ++id) flood.send(request(id, 'flood'))
  const pending = new Set()
  for (let id = 1; id <= 2; ++id) pending.add((await event('share-rpc-request')).token)
  assert.equal(pending.size, 2)
  for (let id = 1; id <= 2; ++id) assert(pending.delete((await event('share-rpc-cancel')).token))
  await event('share-closed')
  live.send(request(1, 'ok'))
  reply(await event('share-rpc-request'), 'alive')
  assert.equal((await live.received.next()).body, 'alive')
})

test('Go charges queued UTF-8 bytes and drops an oversized answer on that socket only', options, async t => {
  const { url, connections } = await relay(t)
  const { add, event, reply } = await start(t, 'go')
  add(share('bytes', url))
  const first = await connections.next()
  await event('share-connected')
  const body = '界'.repeat(235000)
  for (let id = 1; id <= 3; id++) first.send({ ...request(id, 'bytes'), body })
  const active = [await event('share-rpc-request'), await event('share-rpc-request')]
  for (const req of active) assert((await event('share-rpc-cancel')).token === req.token)
  await event('share-closed')
  const next = await connections.next()
  await event('share-connected')
  next.send(request(1, 'bytes'))
  next.send(request(2, 'bytes'))
  const oversized = await event('share-rpc-request')
  const pending = await event('share-rpc-request')
  reply(oversized, 'x'.repeat(1 << 20))
  assert((await event('share-rpc-cancel')).token === pending.token)
  await event('share-closed')
  const restored = await connections.next()
  await event('share-connected')
  restored.send(request(1, 'bytes'))
  const live = await event('share-rpc-request')
  reply(oversized, 'late')
  reply(live, 'current')
  assert.equal((await restored.received.next()).body, 'current')
})

test('Go fixture mode rejects proxy overrides and nonlocal or TLS addresses before dialing', options, async t => {
  assert.throws(() => goSpawn(cli, [], { env: { HTTP_PROXY: 'required' } }), /proxy/)
  assert.throws(() => goSpawn(cli, [], { env: { NODE_EXTRA_CA_CERTS: 'required' } }), /TLS/)
  assert.throws(() => goSpawn(cli, [], { env: { all_proxy: 'required' } }), /proxy/)
  assert.throws(() => new TunnelWorker({ command: { executable: join(build, 'absent'), args: [] } }), { code: 'ENOENT' })
  const { add, event } = await start(t, 'go')
  for (const addr of ['https://127.0.0.1:4321', 'not a url', 'http://nonlocal.invalid:4321']) {
    add(share('unsupported', addr))
    assert.equal((await event('share-error')).reconnectStopped, true)
  }
})

test('Go secure mode requires TLS and the installed Host proxy policy', options, async t => {
  for (const env of [
    { HTTP_PROXY: 'http://127.0.0.1:1' },
    { HTTPS_PROXY: 'socks5://127.0.0.1:1' },
    { NODE_TLS_REJECT_UNAUTHORIZED: '0' },
    { NODE_USE_SYSTEM_CA: '1' },
    { SSL_CERT_FILE: 'unsupported' },
    { NODE_OPTIONS: '--tls-min-v1.3' },
    { NODE_EXTRA_CA_CERTS: 'missing' },
  ]) assert.throws(() => goSpawn(cli, [], {env, secure: true}), /TLS|proxy|CA/)
  const {add,event} = await start(t,'go',true)
  for (const url of ['http://127.0.0.1:8080', 'http://relay.invalid', 'https://test@127.0.0.1:8080']) {
    add(share('insecure',url))
    assert.equal((await event('share-error')).reconnectStopped,true)
  }
})

test('Go delivers an exit to a concurrent stop when the executable disappears before spawn', options, async () => {
  const worker = goSpawn(join(build, 'missing-at-launch'), [], { env: {} })
  const events = []
  worker.on('error', error => events.push(error.code))
  worker.on('exit', () => events.push('exit'))
  const closed = new Promise(resolve => worker.once('close', resolve))
  worker.send({ type: 'shutdown' })
  await closed
  assert.deepEqual(events, ['ENOENT', 'exit'])
  assert.equal(worker.connected, false)
})

test('Go rejects a separate launch proxy before starting the Host or its child', options, async () => {
  const ctx = new Context()
  const worker = new TunnelWorker({ command: { executable: cli, args: [] }, secure: true })
  try {
    ctx.provide('launchEnvironment', {
      get: name => name === 'HTTPS_PROXY' ? { value: 'http://127.0.0.1:1' } : undefined,
    })
    await assert.rejects(mountShareHost(ctx, {}, worker), /same Relay environment/)
    assert.equal(worker.child, undefined)
  } finally {
    await worker.stop()
    await ctx.fiber.dispose()
  }
})

test('Go refuses an oversized Relay frame and keeps another registration live', options, async t => {
  const {url,connections} = await relay(t)
  const {add,event,reply,send} = await start(t,'go')
  add(share('large',url))
  const large = await connections.next()
  await event('share-connected')
  add(share('other',url))
  const other = await connections.next()
  await event('share-connected')
  const frame = request(1,'large')
  const remaining = (1 << 20) - 14 - Buffer.byteLength(JSON.stringify({...frame,body:''}))
  large.send({...frame,body:'x'.repeat(remaining)})
  const exact = await event('share-rpc-request')
  assert.equal(exact.body.length,remaining)
  large.send({...frame,id:2,body:'x'.repeat(remaining+1)})
  assert((await event('share-rpc-cancel')).token===exact.token)
  assert.equal((await event('share-closed')).shareId,'large')
  send({type:'remove-share',shareId:'large'})
  other.send(request(1,'other'))
  reply(await event('share-rpc-request'),'live')
  assert.equal((await other.received.next()).body,'live')
})

test('Go drops queued calls on disconnect and rejects stale tokens after reconnect', options, async t => {
  const { url, connections } = await relay(t)
  const { add, event, reply } = await start(t, 'go')
  add(share('reconnect', url))
  const old = await connections.next()
  await event('share-connected')
  for (let id = 1; id <= 4; id++) old.send(request(id, 'reconnect'))
  old.send(access)
  const active = [await event('share-rpc-request'), await event('share-rpc-request')]
  await event('share-access-state')
  old.socket.terminate()
  for (const req of active) assert((await event('share-rpc-cancel')).token === req.token)
  await event('share-closed')
  const live = await connections.next()
  await event('share-connected')
  assert.equal(live.query.get('sessionMode'), 'view')
  for (const req of active) {
    live.send(request(req.id, 'reconnect'))
    const fresh = await event('share-rpc-request')
    assert.equal(fresh.id, req.id)
    assert(fresh.token !== req.token)
    reply(req, 'late')
    reply(fresh, 'current')
    assert.deepEqual(await live.received.next(), { type: 'share-rpc-res', id: req.id, status: 200, body: 'current' })
  }
})

const poll = (id, stream, reader = actor) => ({
  type: 'share-rpc', id, actor: reader, body: { op: 'stream-next', id: stream },
})

test('Go shares one deadline per socket and releases it on removal', options, async t => {
  const { url, connections } = await relay(t)
  const { child, add, event, send } = await start(t, 'go')
  add(share('clock', url))
  await connections.next()
  await event('share-connected')
  assert.equal(child.batchWindow('other', 4), undefined)
  assert.equal(child.batchWindow('clock', 0), undefined)
  const first = child.batchWindow('clock', 100)
  assert(first instanceof Promise)
  assert.equal(child.batchWindow('clock', 100), first)
  await first
  add(share('remove', url))
  await connections.next()
  await event('share-connected')
  const closing = child.batchWindow('remove', 100)
  assert(closing instanceof Promise)
  send({ type: 'remove-share', shareId: 'remove' })
  await closing
  assert.equal(child.batchWindow('remove', 100), undefined)
})

test('Go separates idle viewer polls from calls, new sessions and their cancellations', options, async t => {
  const { url, connections } = await relay(t)
  const { add, event, reply } = await start(t, 'go')
  add(share('multi', url))
  const link = await connections.next()
  await event('share-connected')
  const other = { ...actor, subjectId: 'another' }
  link.send(poll(1, 100))
  link.send(poll(2, 200, other))
  link.send(poll(3, 300))
  link.send(request(4, 'multi'))
  link.send({ ...request(5, 'multi'), body: { op: 'stream-cancel', id: 200 } })
  link.send(access)
  const pending = []
  for (let id = 1; id <= 5; id++) {
    const req = await event('share-rpc-request')
    assert.equal(req.id, id)
    pending.push(req)
  }
  await event('share-access-state')
  assert.equal(pending[1].actor.subjectId, other.subjectId)
  link.send({ type: 'share-rpc-cancel', id: 2 })
  assert.equal((await event('share-rpc-cancel')).token, pending[1].token)
  reply(pending[1], 'stale')
  reply(pending[2], 'active')
  reply(pending[3], 'ordinary')
  reply(pending[4], 'released')
  const answers = new Map()
  for (let i = 0; i < 3; i++) {
    const { id, body } = await link.received.next()
    answers.set(id, body)
  }
  assert.deepEqual(answers, new Map([[3, 'active'], [4, 'ordinary'], [5, 'released']]))
  link.send(poll(1, 101))
  assert.equal((await event('share-rpc-cancel')).token, pending[0].token)
  const replacement = await event('share-rpc-request')
  reply(pending[0], 'superseded')
  reply(replacement, 'fresh')
  assert.equal((await link.received.next()).body, 'fresh')
})

test('Go fans out equal authorized results with distinct ids and isolates personalized answers', options, async t => {
  const { url, connections } = await relay(t)
  const { add, event, reply } = await start(t, 'go')
  add(share('devices', url))
  const link = await connections.next()
  await event('share-connected')
  const ids = [1, 2, 39, 400, 601, Number.MAX_SAFE_INTEGER]
  for (const id of ids) link.send(poll(id, id, { ...actor, subjectId: 'viewer-' + id }))
  link.send(access)
  const requests = []
  for (const id of ids) {
    const req = await event('share-rpc-request')
    assert.equal(req.id, id)
    requests.push(req)
  }
  await event('share-access-state')
  const shared = { values: [{ type: 'event', data: '协作 🌱' }] }
  const bodies = [shared, shared, { failure: { code: 'denied' } }, null, { fork: 'personal' }, shared]
  const statuses = [200, 200, 403, 204, 200, 200]
  for (const [index, req] of requests.entries()) reply(req, bodies[index], { status: statuses[index] })
  for (const [index, id] of ids.entries()) {
    assert.deepEqual(await link.received.next(), {
      type: 'share-rpc-res', id, status: statuses[index], body: bodies[index],
    })
  }
})

test('Go drops a partial poll batch on removal and accepts only fresh answers on the next registration', options, async t => {
  const { url, connections } = await relay(t)
  const { add, event, reply, send } = await start(t, 'go')
  const spec = share('multi', url)
  add(spec)
  const first = await connections.next()
  await event('share-connected')
  first.send(poll(1, 101))
  first.send(poll(2, 102))
  const active = await event('share-rpc-request')
  const late = await event('share-rpc-request')
  reply(active, 'old')
  send({ type: 'remove-share', shareId: 'multi' })
  assert.equal((await event('share-rpc-cancel')).token, late.token)
  await first.closed
  add(spec)
  const second = await connections.next()
  await event('share-connected')
  second.send(poll(2, 102))
  const current = await event('share-rpc-request')
  reply(late, 'prior generation')
  reply(current, 'current')
  assert.deepEqual(await second.received.next(), { type: 'share-rpc-res', id: 2, status: 200, body: 'current' })
})

test('Go isolates an oversized poll response from other shares', options, async t => {
  const { url, connections } = await relay(t)
  const { add, event, reply } = await start(t, 'go')
  add(share('large', url))
  const large = await connections.next()
  await event('share-connected')
  add(share('other', url))
  const other = await connections.next()
  await event('share-connected')
  large.send(poll(1, 1))
  reply(await event('share-rpc-request'), '界'.repeat(350000))
  assert.equal((await event('share-closed')).shareId, 'large')
  other.send(poll(1, 1))
  reply(await event('share-rpc-request'), undefined)
  assert.deepEqual(await other.received.next(), { type: 'share-rpc-res', id: 1, status: 200 })
})

test('Go handles cancels and authority changes even when both dispatch slots are held', options, async t => {
  const { url, connections } = await relay(t)
  const { add, event, reply, send } = await start(t, 'go')
  add(share('q', url))
  const link = await connections.next()
  await event('share-connected')
  for (let id = 1; id <= 5; id++) link.send(request(id, 'q'))
  const first = await event('share-rpc-request')
  const second = await event('share-rpc-request')
  link.send({ type: 'share-rpc-cancel', id: 3 })
  link.send({ ...request(4, 'q'), body: { marker: 'replacement' } })
  link.send(access)
  assert.equal((await event('share-access-state')).version, access.version)
  link.send({ type: 'share-rpc-cancel', id: 1 })
  assert((await event('share-rpc-cancel')).token === first.token)
  const fifth = await event('share-rpc-request')
  assert.equal(fifth.id, 5)
  reply(first, 'late')
  reply(second, 'ok')
  const fourth = await event('share-rpc-request')
  assert.equal(fourth.id, 4)
  assert.equal(fourth.body.marker, 'replacement')
  assert.equal((await link.received.next()).id, 2)
  link.send(request(6, 'q'))
  link.send({ ...access, version: 8 })
  await event('share-access-state')
  send({ type: 'remove-share', shareId: 'q' })
  assert((await event('share-rpc-cancel')).token === fifth.token)
  assert((await event('share-rpc-cancel')).token === fourth.token)
  assert.equal((await link.closed)[0], 1000)
})

for (const resume of [true, false]) {
  const intent = resume ? 'delivers all 48 answers after a short pause' : 'bounds a sustained stalled write'
  test('Go ' + intent + ' while the other share stays live', options, async t => {
    const { url, connections } = await relay(t)
    const { add, event, reply, send } = await start(t, 'go')
    add(share('slow', url))
    const slow = await connections.next()
    await event('share-connected')
    add(share('ok', url))
    const healthy = await connections.next()
    await event('share-connected')
    const body = 'x'.repeat(256 * 1024)
    const burst = 48
    const answered = []
    slow.socket.pause()
    t.after(() => slow.socket.resume())
    const startPause = performance.now()
    const held = resume ? delay(2500) : undefined
    for (let id = 1; id <= burst; id++) slow.send(request(id, 'slow'))
    slow.send(access)
    const replyOnce = req => {
      assert.equal(req.shareId, 'slow')
      assert.equal(req.id, answered.length + 1)
      answered.push(req.id)
      reply(req, body)
    }
    for (let id = 1; id <= 2; id++) replyOnce(await event('share-rpc-request'))
    // A distinct share and a control message on the stalled one must make progress.
    while (true) {
      const next = await event()
      if (next.type === 'share-access-state') break
      assert.equal(next.type, 'share-rpc-request')
      replyOnce(next)
    }
    healthy.send(request(1, 'ok'))
    while (true) {
      const req = await event('share-rpc-request')
      if (req.shareId === 'ok') {
        reply(req, 'live')
        break
      }
      replyOnce(req)
    }
    assert.equal((await healthy.received.next()).body, 'live')
    if (resume) {
      await held
      slow.socket.resume()
      while (answered.length < burst) replyOnce(await event('share-rpc-request'))
      for (let id = 1; id <= burst; id++) {
        const response = await slow.received.next()
        assert.equal(response.id, id)
        assert(response.body === body)
      }
    } else {
      while (true) {
        const next = await event()
        if (next.type === 'share-closed') {
          assert.equal(next.shareId, 'slow')
          break
        }
        assert.equal(next.type, 'share-rpc-request')
        replyOnce(next)
      }
      assert(answered.length < burst)
      assert(performance.now() - startPause >= 4900)
      send({ type: 'remove-share', shareId: 'slow' })
      slow.socket.resume()
      await slow.closed
    }
    healthy.send(request(2, 'ok'))
    reply(await event('share-rpc-request'), 'still live')
    assert.equal((await healthy.received.next()).body, 'still live')
  })
}

test('Go Host loss closes the live connection and exits', options, async t => {
  const { url, connections } = await relay(t)
  const { add, child, event } = await start(t, 'go')
  add(share('host-loss', url))
  const link = await connections.next()
  await event('share-connected')
  const exited = once(child, 'exit')
  child.child.stdin.end()
  await link.closed
  assert.deepEqual(await exited, [0, null])
})

test('Go echoes a peer close and cancels the scheduled reconnect on removal', options, async t => {
  const { url, connections } = await relay(t)
  const { add, event, send } = await start(t, 'go')
  add(share('close', url))
  const link = await connections.next()
  await event('share-connected')
  link.socket.close(1000, 'local')
  assert.equal((await link.closed)[0], 1000)
  await event('share-closed')
  send({ type: 'remove-share', shareId: 'close' })
})

test('Go replacement follows observed exit and replays the Host access snapshot', options, async t => {
  const dir = await mkdtemp(join(build, 'crash-'))
  const before = { TEMP: process.env.TEMP, TMP: process.env.TMP, TMPDIR: process.env.TMPDIR }
  Object.assign(process.env, { TEMP: dir, TMP: dir, TMPDIR: dir })
  try {
    const { url, connections } = await relay(t)
    const worker = new TunnelWorker({ command: { executable: cli, args: [] } })
    const events = queue()
    worker.onEvent(e => events.push(e))
    try {
      worker.send({ type: 'add-share', share: share('crash', url) })
      const old = worker.child
      const first = await connections.next()
      assert.equal((await events.next()).type, 'ready')
      assert.equal((await events.next()).type, 'share-connected')
      first.send(access)
      first.send(request(1, 'crash'))
      assert.equal((await events.next()).type, 'share-access-state')
      const oldRequest = await events.next()
      const exited = once(old, 'exit')
      old.kill('SIGKILL')
      await exited
      await first.closed
      assert.equal((await events.next()).type, 'share-rpc-cancel')
      assert.equal((await events.next()).type, 'share-error')
      const second = await connections.next()
      assert.equal((await events.next()).type, 'ready')
      assert.equal((await events.next()).type, 'share-connected')
      assert.equal(second.query.get('sessionMode'), 'view')
      assert.deepEqual(second.query.getAll('allowedSubjectId'), access.allowedSubjectIds)
      assert(worker.child.pid !== old.pid)
      second.send(request(1, 'crash'))
      const current = await events.next()
      assert(current.token !== oldRequest.token)
      for (const req of [oldRequest, current]) worker.send({ type: 'share-rpc-response', id: 1, token: req.token,
        shareId: 'crash', status: 200, body: req === oldRequest ? 'stale' : 'live' })
      assert.equal((await second.received.next()).body, 'live')
    } finally { await worker.stop() }
  } finally {
    for (const [key,value] of Object.entries(before)) {
      if (value === undefined) delete process.env[key]
      else process.env[key] = value
    }
    await rm(dir, { recursive: true, force: true, maxRetries: 10, retryDelay: 100 })
  }
})
