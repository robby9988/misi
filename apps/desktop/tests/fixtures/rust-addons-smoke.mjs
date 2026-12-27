/** Check Windows x64 accelerators with the target runtime's own package loader. */

import assert from 'node:assert/strict'
import { dirname, join } from 'node:path'
import { zstdCompressSync } from 'node:zlib'

/**
 * Exercise both text operations, terminal sequence detection and UTF-8 frame offsets.
 * @param {NodeJS.Require} requireRuntime - Loader rooted at the prepared Desktop application.
 */
export function checkRustAddons(requireRuntime) {
  const load = (name, file) => {
    const directory = dirname(requireRuntime.resolve(`@deepseek-ai/dsh-${name}/package.json`))
    return requireRuntime(join(directory, 'native', file))
  }
  const patch = load('fs-patch', 'dsh_fs_patch_native.node')
  assert.deepEqual(patch.diffHunks('a\n', 'b\n', 3), [{ oldText: 'a', newText: 'b' }])
  const hunk = { lineNumber: 2, oldLines: ['a'], newLines: ['b'], isEndOfFile: false }
  assert.deepEqual(patch.applyHunks('a\n', [hunk]), { ok: true, after: 'b\n' })
  const scanner = load('terminal-bash', 'dsh_terminal_native.node')
  assert.equal(scanner.canEvictPrefix(Buffer.from('\x1b]title')), false)
  assert.equal(scanner.canEvictPrefix(Buffer.from('\x1b]title\x07')), true)
  const session = load('session-persistence-jsonl', 'dsh_session_zstd.node')
  const frames = session.decodeFrames(Buffer.concat([zstdCompressSync('会'), zstdCompressSync('话')]))
  assert.equal(frames.bytes.toString(), '会话')
  assert.deepEqual([...frames.ends], [3, 6])
}
