import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { resolve } from 'node:path'
import { once } from 'node:events'
import { isMainThread, Worker } from 'node:worker_threads'
import { zstdCompressSync } from 'node:zlib'
import { structuredPatch } from 'diff'
import ts from 'typescript'
import { imports, publishImage } from './pe-imports.mjs'

// A data URL keeps the reference module's file-relative addon loader disabled.
const reference = readFileSync(new URL('../../../packages/fs/fs-patch/src/apply.ts', import.meta.url), 'utf8')
const js = ts.transpile(reference, { target: ts.ScriptTarget.ESNext, module: ts.ModuleKind.ESNext })
const { applyHunksJs } = await import('data:text/javascript,' + encodeURIComponent(js))

const root = resolve(import.meta.dirname, '..')
const output = resolve(root, 'lib/win32-x64')
const binary = resolve(output, 'dsh_kernel_napi.node')
if (isMainThread) {
  const target = 'x86_64-pc-windows-msvc'
  const toolchain = '1.100.1'
  const flags = '-C target-feature=+crt-static'
  execFileSync('cargo', ['+' + toolchain, 'rustc', '--release', '--locked', '--offline', '--target', target,
    '--target-dir', 'target', '-p', 'dsh-kernel-napi', '--', '-C', 'target-feature=+crt-static'], {
    cwd: root, stdio: 'inherit',
    env: { ...process.env, RUSTFLAGS: flags, CFLAGS_x86_64_pc_windows_msvc: '/MT' },
  })

  const dll = readFileSync(resolve(root, 'target', target, 'release', 'dsh_kernel_napi.dll'))
  const manifest = {
    toolchain, target, size: dll.length,
    sha256: createHash('sha256').update(dll).digest('hex'),
    imports: imports(dll),
  }
  mkdirSync(output, { recursive: true })
  publishImage(root, binary, dll)
  writeFileSync(resolve(output, 'dsh_kernel_napi.json'), JSON.stringify(manifest, null, 2) + '\n')
  console.log('PE32+ x64 static CRT check passed', manifest)
}

const api = createRequire(import.meta.url)(binary)
const names = ['applyHunks', 'canEvictPrefix', 'decodeFrames', 'diffHunks', 'listSessions',
  'readSessionEventsByType', 'readSessionSnapshot', 'readSessionTailIndexed', 'translateDeepSeekSse', 'writeSessionForTest']
assert.deepEqual(Object.keys(api).sort(), names)
assert.equal(JSON.parse(api.translateDeepSeekSse([], 'model')).error, 'STREAM_CLOSED')
const hunk = { lineNumber: 8, oldLines: ['b'], newLines: ['B'], isEndOfFile: false }
for (const [before, hunks] of [
  ['abc', []], ['a\nb', [hunk]], ['a\nb', [{ ...hunk, context: 'a', oldLines: ['missing'] }]],
  ['b', [{ ...hunk, context: 'missing' }]], ['b', [{ ...hunk, oldLines: ['b', ''] }]],
  ['b', [hunk, { ...hunk, isEndOfFile: true, newLines: [] }]],
  ['“a”—b', [{ ...hunk, oldLines: ['"a"-b'] }]],
]) {
  assert.deepEqual(api.applyHunks(before, hunks), applyHunksJs(before, hunks))
}

// fs-patch exposes only native dispatch for diffs. These single-edit fixtures
// compare LF-inclusive keys and omit one display LF on each side.
for (const [before, after, context, expected] of [
  ['a', 'a', 0, []],
  ['a', 'a\n', 0, [{ oldText: 'a', newText: 'a' }]],
  ['a\n', 'a', 0, [{ oldText: 'a', newText: 'a' }]],
  ['', 'b\n', 0, [{ oldText: null, newText: 'b' }]],
  ['a\n', '', 0, [{ oldText: 'a', newText: '' }]],
  ['a\nb\nc\n', 'a\nB\nc\n', 1, [{ oldText: 'a\nb\nc', newText: 'a\nB\nc' }]],
]) {
  const referenceHunks = structuredPatch('', '', before, after, '', '', { context }).hunks.map(({ lines }) => {
    const old = lines.filter(line => /^[ -]/.test(line)).map(line => line.slice(1))
    const next = lines.filter(line => /^[ +]/.test(line)).map(line => line.slice(1))
    return { oldText: old.length ? old.join('\n') : null, newText: next.join('\n') }
  })
  assert.deepEqual(referenceHunks, expected)
  assert.deepEqual(api.diffHunks(before, after, context), referenceHunks)
}
assert.equal(api.canEvictPrefix(Buffer.from('\x1b[31')), false)
assert.equal(api.canEvictPrefix(Buffer.from('\x1b[31m')), true)
assert.deepEqual(api.decodeFrames(Buffer.alloc(0)), { bytes: Buffer.alloc(0), ends: new Uint32Array() })
const rows = [{ type: 'session', id: 'id', version: 4, createdAt: 1 },
  { type: 'turn/start', time: 2 }, { type: 'turn/end', time: 3 }]
const lines = rows.map(row => Buffer.from(JSON.stringify(row) + '\n'))
const source = Buffer.concat(lines.map(line => zstdCompressSync(line)))
const batch = api.decodeFrames(source)
assert.deepEqual(batch.bytes, Buffer.concat(lines))
assert.deepEqual(batch.ends, Uint32Array.from(lines, (_, i) => Buffer.concat(lines.slice(0, i + 1)).length))
assert.equal(api.decodeFrames(source.subarray(0, -1)), null)
const sessions = mkdtempSync(resolve(output, 'smoke-'))
try {
  const directory = resolve(sessions, 'project/id')
  mkdirSync(directory, { recursive: true })
  const file = resolve(directory, 'session.v4.jsonl.zstd')
  writeFileSync(file, source)
  assert.equal(JSON.parse(api.listSessions(sessions)).items[0].header.id, 'id')
  assert.equal(JSON.parse(api.listSessions(sessions, 2)).items.length, 0)
  assert.deepEqual(JSON.parse(api.readSessionSnapshot(file)).events, rows.slice(1))
  assert.deepEqual(JSON.parse(api.readSessionSnapshot(file, 1)).events, rows.slice(1, 2))
  const cache = resolve(sessions, 'cache/session-index')
  assert.deepEqual(JSON.parse(api.readSessionTailIndexed(file, null, 0)).events, [])
  assert.deepEqual(JSON.parse(api.readSessionTailIndexed(file)).events, rows.slice(1))
  const tail = JSON.parse(api.readSessionTailIndexed(file, cache, 1))
  assert.equal(tail.indexHit, false)
  assert.deepEqual(tail.events, rows.slice(-1))
  const selected = JSON.parse(api.readSessionEventsByType(file, ['turn/start', 'turn/end'], cache, 1))
  assert.equal(selected.indexHit, true)
  assert.deepEqual(selected.events, rows.slice(1, 2))
  assert.deepEqual(JSON.parse(api.readSessionEventsByType(file, ['turn/end'])).events, rows.slice(-1))
} finally {
  rmSync(sessions, { recursive: true, force: true })
}
if (isMainThread) {
  console.log('Node smoke passed:', names.join(', '))
  const exits = await Promise.all(Array.from({ length: 4 }, () => once(new Worker(new URL(import.meta.url)), 'exit')))
  assert.deepEqual(exits, [[0], [0], [0], [0]])
  console.log('Worker smoke passed, exit codes:', exits.flat())
}
