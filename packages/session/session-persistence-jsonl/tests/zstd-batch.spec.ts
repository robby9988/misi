import { zstdCompressSync } from 'node:zlib'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { CurrentFrameReader } from '../src/zstd-batch.ts'
import { scanZstdFrames } from '../src/zstd.ts'
import { PublicZstdFrameDecoder } from '../src/zstd-public-decoder.ts'

const load = vi.hoisted(() => vi.fn<() => object>())
const existsSync = vi.hoisted(() => vi.fn(() => false))
vi.mock('node:fs', () => ({ existsSync }))
vi.mock('node:module', () => ({ createRequire: () => load }))

const frame = zstdCompressSync('x')
const source = Buffer.concat(Array<Buffer>(4097).fill(frame))

function decode(input: Buffer = source, reader = new CurrentFrameReader()): Buffer {
  const decoder = new PublicZstdFrameDecoder()
  try {
    const iterator = reader.decode(input, scanZstdFrames(input).frames, decoder)
    return Buffer.concat(Array.from(iterator, bytes => Buffer.from(bytes)))
  } finally {
    decoder.close()
  }
}

beforeEach(() => { vi.stubEnv('FAST_ANYTHING_DISABLE', undefined) })
afterEach(() => {
  vi.unstubAllEnvs()
  load.mockReset()
})

describe('current Zstandard frame batches', () => {
  it.each([
    [true, '../../../../native/kernel/lib/win32-x64/dsh_kernel_napi.node'],
    [false, '../native/dsh_session_zstd.node'],
  ] as const)('selects one decoder when kernel availability is %s', (available, specifier) => {
    existsSync.mockReturnValueOnce(available)
    load.mockReturnValue({})
    expect(decode().length).toBe(4097)
    expect(load).toHaveBeenCalledExactlyOnceWith(specifier)
  })

  it('returns empty frames and all verified plaintext from consecutive batches', () => {
    const empty = zstdCompressSync('')
    const batch = Buffer.concat([empty, ...Array<Buffer>(511).fill(frame)])
    const input = Buffer.concat(Array<Buffer>(8).fill(batch))
    const ends = Uint32Array.from({ length: 512 }, (_, index) => index)
    const decodeFrames = vi.fn(() => ({ bytes: Buffer.alloc(511, 'x'), ends }))
    load.mockReturnValue({ decodeFrames })
    expect(decode(input).toString()).toBe('x'.repeat(4088))
    expect(decodeFrames).toHaveBeenCalledTimes(8)
    expect(decodeFrames).toHaveBeenCalledWith(batch)
  })

  it('preserves the verified prefix when a later batch needs the Node decoder', () => {
    const decodeFrames = vi.fn().mockImplementationOnce((input: Buffer) => {
      const count = input.length / frame.length
      return {
        bytes: Buffer.alloc(count, 'x'),
        ends: Uint32Array.from({ length: count }, (_, index) => index + 1),
      }
    }).mockImplementationOnce(() => { throw new Error('native call failed') })
    load.mockReturnValue({ decodeFrames })
    expect(decode().toString()).toBe('x'.repeat(4097))
    expect(decodeFrames).toHaveBeenCalledTimes(2)
  })

  it('leaves logs below the frame threshold and oversized batches to Node', () => {
    expect(decode(source.subarray(0, 4095 * frame.length)).toString()).toBe('x'.repeat(4095))
    const payload = Buffer.alloc(1_048_576)
    let state = 1234
    for (let index = 0; index < payload.length; index += 1) {
      state = (Math.imul(state, 1_664_525) + 1_013_904_223) >>> 0
      payload[index] = state >>> 24
    }
    const result = decode(Buffer.concat([zstdCompressSync(payload), source]))
    expect(result.subarray(0, payload.length).equals(payload)).toBe(true)
    expect(result.subarray(payload.length).toString()).toBe('x'.repeat(4097))
    expect(load).not.toHaveBeenCalled()
  })

  it('remembers missing or incompatible binaries for the lifetime of a backend', () => {
    load.mockImplementationOnce(() => { throw new Error('missing') })
    load.mockReturnValue({})
    for (const reader of [new CurrentFrameReader(), new CurrentFrameReader()]) {
      expect(decode(source, reader).toString()).toBe('x'.repeat(4097))
      expect(decode(source, reader).toString()).toBe('x'.repeat(4097))
    }
    expect(load).toHaveBeenCalledTimes(2)
  })

  it('bypasses both loading and a cached decoder while FAST_ANYTHING_DISABLE is nonempty', () => {
    const reader = new CurrentFrameReader()
    const decodeFrames = vi.fn(() => null)
    load.mockReturnValue({ decodeFrames })
    vi.stubEnv('FAST_ANYTHING_DISABLE', '0')
    expect(decode(source, reader).toString()).toBe('x'.repeat(4097))
    expect(load).not.toHaveBeenCalled()
    vi.stubEnv('FAST_ANYTHING_DISABLE', '')
    expect(decode(source, reader).toString()).toBe('x'.repeat(4097))
    vi.stubEnv('FAST_ANYTHING_DISABLE', '1')
    expect(decode(source, reader).toString()).toBe('x'.repeat(4097))
    expect(decodeFrames).toHaveBeenCalledTimes(1)
    vi.stubEnv('FAST_ANYTHING_DISABLE', undefined)
    expect(decode(source, reader).toString()).toBe('x'.repeat(4097))
    expect(decodeFrames).toHaveBeenCalledTimes(2)
    expect(load).toHaveBeenCalledTimes(1)
  })

  it('discards declined and inconsistent batches before exposing any plaintext', () => {
    const ends = Uint32Array.from({ length: 512 }, (_, index) => index + 1)
    ends[7] = 0
    for (const invalid of [
      null,
      { bytes: Buffer.alloc(1), ends: [1] },
      { bytes: Buffer.alloc(1), ends: new Uint32Array([1]) },
      { bytes: Buffer.alloc(1), ends },
      { bytes: Buffer.alloc(512), ends },
    ]) {
      load.mockReturnValue({ decodeFrames: () => invalid })
      expect(decode().toString()).toBe('x'.repeat(4097))
    }
  })
})
