// Run each workload in a fresh process with node --import tsx/esm.
import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { resolve } from 'node:path'
import { zstdCompressSync } from 'node:zlib'

delete process.env.FAST_ANYTHING_DISABLE
const workload = process.argv[2]
const kernel = resolve(import.meta.dirname, '../lib/win32-x64/dsh_kernel_napi.node')
const cache = createRequire(import.meta.url).cache
assert.equal(cache[kernel], undefined)

async function prepare() {
  switch (workload) {
    case 'apply': {
      const { applyHunks } = await import('../../../packages/fs/fs-patch/src/apply.ts')
      const lines = Array.from({ length: 100_000 }, (_, i) => 'value ' + i)
      const before = lines.join('\n') + '\n'
      const hunks = Array.from({ length: 100 }, (_, i) => ({
        lineNumber: i + 1, oldLines: [lines[i * 1000]], newLines: ['changed'], isEndOfFile: false,
      }))
      assert.equal(applyHunks(before, hunks).ok, true)
      return () => applyHunks(before, hunks)
    }
    case 'diff': {
      const { computeHunkDiffs } = await import('../../../packages/fs/tool-fs/src/diff.ts')
      const lines = Array.from({ length: 3000 }, (_, i) => 'value ' + i)
      const before = lines.join('\n')
      const after = lines.map((line, i) => i % 30 === 0 ? line + ' changed' : line).join('\n')
      assert.equal(computeHunkDiffs('file', before, after).length, 100)
      return () => computeHunkDiffs('file', before, after)
    }
    case 'terminal': {
      const { EmulatorBuffer } = await import('../../../packages/terminal/terminal-bash/src/emulator-buffer.ts')
      const chunk = '\x1b]0;' + 'x'.repeat(251) + '\x07'
      return () => {
        const queue = new EmulatorBuffer(4096, 256)
        let dropped = 0
        for (let i = 0; i < 20_000; i++) dropped += queue.append(chunk)
        const retained = []
        while (queue.bytes) retained.push(queue.shift())
        return { dropped, retained }
      }
    }
    case 'zstd': {
      const { CurrentFrameReader } = await import('../../../packages/session/session-persistence-jsonl/src/zstd-batch.ts')
      const { scanZstdFrames, createZstdFrameDecoder } = await import('../../../packages/session/session-persistence-jsonl/src/zstd.ts')
      const frame = zstdCompressSync(JSON.stringify({ type: 'turn/start', text: 'x'.repeat(128) }) + '\n')
      const source = Buffer.concat(Array(4096).fill(frame))
      const { frames } = scanZstdFrames(source)
      assert.equal(frames.length, 4096)
      const reader = new CurrentFrameReader()
      return () => {
        const decoder = createZstdFrameDecoder()
        try {
          return Buffer.concat(Array.from(reader.decode(source, frames, decoder), bytes => Buffer.from(bytes)))
        } finally {
          decoder.close()
        }
      }
    }
    default: throw new Error('Expected apply, diff, terminal or zstd')
  }
}

const run = await prepare()
const reference = run()
const loaded = Object.keys(cache).filter(path => /dsh_(kernel_napi|fs_patch_native|session_zstd|terminal_native)\.node$/.test(path))
assert.deepEqual(loaded, [kernel])
console.log(workload, loaded)
const samples = { kernel: [], disabled: [] }
for (let round = 0; round < 12; round++) {
  for (const mode of round % 2 ? ['disabled', 'kernel'] : ['kernel', 'disabled']) {
    if (mode === 'disabled') process.env.FAST_ANYTHING_DISABLE = '1'
    else delete process.env.FAST_ANYTHING_DISABLE
    const start = performance.now()
    const result = run()
    const elapsed = performance.now() - start
    assert.deepEqual(result, reference)
    if (round >= 3) samples[mode].push(elapsed)
  }
}
for (const [mode, times] of Object.entries(samples)) {
  console.log(mode, 'median ms', times.toSorted((a, b) => a - b)[4].toFixed(3))
}
