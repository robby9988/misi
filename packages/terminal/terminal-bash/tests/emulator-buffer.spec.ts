import { Buffer } from 'node:buffer'
import { describe, expect, it } from 'vitest'
import { EmulatorBuffer } from '../src/emulator-buffer.ts'

function drain(buffer: EmulatorBuffer): string[] {
  const chunks: string[] = []
  while (buffer.bytes > 0) chunks.push(buffer.shift())
  return chunks
}

describe('EmulatorBuffer', () => {
  it('coalesces small writes and splits larger ones on UTF-8 boundaries within chunkBytes', () => {
    const buffer = new EmulatorBuffer(32, 5)
    expect(buffer.append('ab')).toBe(0)
    // Tail has 3 bytes left; a 4-byte emoji forces a fresh chunk rather than splitting code points.
    expect(buffer.append('😀')).toBe(0)
    // Next chunk holds '😀' (4 bytes) + 'c' (1 byte) = 5 bytes, then '界d' (4 bytes) in a new chunk.
    expect(buffer.append('c界d')).toBe(0)
    expect(buffer.bytes).toBe(11)

    const chunks = drain(buffer)
    expect(chunks).toEqual(['ab', '😀c', '界d'])
    expect(chunks.every(chunk => Buffer.byteLength(chunk) <= 5)).toBe(true)
    expect(buffer.bytes).toBe(0)
  })

  it('splits a single oversized multibyte append across fresh chunks without splitting code points', () => {
    const buffer = new EmulatorBuffer(32, 5)
    expect(buffer.append('aa😀bb界cc')).toBe(0)
    const chunks = drain(buffer)
    expect(chunks.join('')).toBe('aa😀bb界cc')
    expect(chunks.every(chunk => chunk.length > 0 && Buffer.byteLength(chunk) <= 5)).toBe(true)
  })

  it('evicts partial and whole plain chunks while advancing past UTF-8 continuation bytes', () => {
    // Partial eviction from a single chunk.
    const single = new EmulatorBuffer(6, 6)
    expect(single.append('a😀b')).toBe(0)
    expect(single.append('cd')).toBe(5)
    expect(drain(single)).toEqual(['b', 'cd'])

    // Partial eviction from the first of multiple chunks.
    const multi = new EmulatorBuffer(10, 5)
    expect(multi.append('abcde')).toBe(0)
    expect(multi.append('12345')).toBe(0)
    expect(multi.append('XY')).toBe(2)
    expect(drain(multi)).toEqual(['cde', '12345', 'XY'])

    // Continuation bytes reaching the end of the head chunk shift it off instead of leaving an empty chunk.
    const trailingEmoji = new EmulatorBuffer(10, 5)
    expect(trailingEmoji.append('a😀')).toBe(0)
    expect(trailingEmoji.append('bcde')).toBe(0)
    expect(trailingEmoji.append('123')).toBe(5)
    const chunks = drain(trailingEmoji)
    expect(chunks).toEqual(['bcde1', '23'])
    expect(chunks.every(chunk => chunk.length > 0)).toBe(true)

    // Whole-chunk eviction stops once remaining bytes fit the limit.
    const whole = new EmulatorBuffer(8, 4)
    expect(whole.append('aaaa')).toBe(0)
    expect(whole.append('bbbb')).toBe(0)
    expect(whole.append('cccc')).toBe(4)
    expect(drain(whole)).toEqual(['bbbb', 'cccc'])

    // Shifting every plain chunk when incoming data alone exceeds the limit falls through to retainedTail.
    const overflowAll = new EmulatorBuffer(6, 4)
    expect(overflowAll.append('aaaa')).toBe(0)
    expect(overflowAll.append('123456789')).toBe(7)
    expect(drain(overflowAll).join('')).toBe('456789')
  })

  it('retains crossing escape controls and skips earlier or oversized controls on overflow', () => {
    // Existing buffered chunk with ESC falls back to concatenating and scanning retainedTail.
    const crossing = new EmulatorBuffer(12, 8)
    expect(crossing.append('\x1b[31m')).toBe(0)
    expect(crossing.append('xxxx\x1b[6n123456')).toBe(7)
    expect(drain(crossing).join('')).toBe('xx\x1b[6n123456')

    // Complete control before cut is dropped; control at/after cut is kept without duplicating;
    // multibyte char at cut advances past continuation bytes.
    const mixed = new EmulatorBuffer(12, 12)
    expect(mixed.append('\x1b[0mAAAA\x1b[32m界\x1b[6nZ')).toBe(11)
    expect(drain(mixed).join('')).toBe('\x1b[32m\x1b[6nZ')

    // Single append larger than limit with no ESC trims directly on UTF-8 boundary.
    const plainHuge = new EmulatorBuffer(5, 5)
    expect(plainHuge.append('xx😀yy')).toBe(6)
    expect(drain(plainHuge).join('')).toBe('yy')

    // Control larger than remaining budget is discarded rather than replayed partially.
    const oversizedControl = new EmulatorBuffer(8, 8)
    expect(oversizedControl.append(`aa\x1b]0;${'x'.repeat(12)}\x07OK`)).toBe(19)
    expect(drain(oversizedControl).join('')).toBe('OK')

    // Oversized control reaching the very end leaves an empty buffer.
    const allOversized = new EmulatorBuffer(6, 6)
    expect(allOversized.append(`\x1b]0;${'z'.repeat(10)}\x07`)).toBe(15)
    expect(allOversized.bytes).toBe(0)
  })

  it('clears queued chunks and resets byte count for subsequent appends', () => {
    const buffer = new EmulatorBuffer(16, 8)
    buffer.append('hello world')
    expect(buffer.bytes).toBe(11)
    buffer.clear()
    expect(buffer.bytes).toBe(0)
    buffer.append('ok')
    expect(drain(buffer)).toEqual(['ok'])
  })

  it('bounds queued backlog under a 10 MiB output flood while preserving the newest tail', () => {
    const limit = 1024 * 1024
    const chunk = 64 * 1024
    const buffer = new EmulatorBuffer(limit, chunk)
    const block = 'A'.repeat(65_536)
    let dropped = 0
    for (let i = 0; i < 160; i++) {
      dropped += buffer.append(block)
      expect(buffer.bytes).toBeLessThanOrEqual(limit)
    }
    dropped += buffer.append('FINAL_PROMPT$ ')
    expect(dropped).toBeGreaterThan(9 * 1024 * 1024)
    expect(buffer.bytes).toBeLessThanOrEqual(limit)
    const drained = drain(buffer).join('')
    expect(drained.endsWith('FINAL_PROMPT$ ')).toBe(true)
  })
})
