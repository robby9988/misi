/**
 * Property-based tests for JSONL persistence encoding, incremental log scanning,
 * and Zstandard multi-frame structural boundaries.
 */

import fc from 'fast-check'
import { describe, expect, it } from 'vitest'
import { brandString } from '@deepseek-ai/dsh-brand'
import { createUserMessage } from '@deepseek-ai/dsh-llm'
import {
  SESSION_FORMAT_VERSION,
  SessionSeq,
  type SessionEvent,
  type SessionHeader,
  type SessionId,
} from '@deepseek-ai/dsh-session'
import {
  encodeSegment,
  eventLines,
  projectKey,
  scanLog,
  SessionLogScanner,
  toHeaderLine,
} from '../src/format.ts'
import {
  compressZstdFrame,
  decompressZstdFrame,
  scanZstdFrames,
} from '../src/zstd.ts'

describe('JSONL persistence properties', () => {
  it('encodeSegment is injective and path-safe over arbitrary non-empty UTF-16 strings', () => {
    const trickyChar = fc.oneof(
      fc.constantFrom('.', '/', '\\', '~', '\0', '-', '_', ':', ' ', '\uD800', '\uDC00'),
      fc.string({ minLength: 1, maxLength: 1 }),
    )
    const segmentArb = fc.array(trickyChar, { minLength: 1, maxLength: 24 }).map(parts => parts.join(''))

    fc.assert(fc.property(segmentArb, segmentArb, (a, b) => {
      const ea = encodeSegment(a)
      const eb = encodeSegment(b)
      if (a !== b) expect(ea).not.toBe(eb)
      else expect(ea).toBe(eb)

      for (const encoded of [ea, eb]) {
        expect(encoded.length).toBeGreaterThan(0)
        expect(encoded).not.toBe('.')
        expect(encoded).not.toBe('..')
        expect(encoded).not.toMatch(/[/\\\0]/)
      }
    }), { numRuns: 400, examples: [['.', '~002E'], ['..', '~002E~002E'], ['a/b', 'a~002Fb']] })
  })

  it('projectKey always returns a bounded single filesystem-safe component', () => {
    fc.assert(fc.property(fc.string({ minLength: 1, maxLength: 400 }), (cwd) => {
      const key = projectKey(cwd)
      expect(key.startsWith('--')).toBe(true)
      expect(key.endsWith('--')).toBe(true)
      expect(key.length).toBeLessThanOrEqual(255)
      expect(key).not.toMatch(/[/\\\0:]/)
    }), { numRuns: 300 })
  })

  it('SessionLogScanner matches scanLog under arbitrary chunk boundaries and caller buffer overwrites', () => {
    fc.assert(fc.property(
      fc.array(fc.string({ maxLength: 40 }), { maxLength: 12 }),
      fc.array(fc.integer({ min: 1, max: 24 }), { maxLength: 60 }),
      (texts, cuts) => {
        const header: SessionHeader = {
          version: SESSION_FORMAT_VERSION,
          id: brandString<SessionId>('scan-prop'),
          createdAt: 100,
          isSeeded: false,
        }
        const headerBuf = Buffer.from(`${JSON.stringify(toHeaderLine(header))}\n`, 'utf8')
        const events: SessionEvent[] = texts.map((text, index) => ({
          type: 'user/message',
          seq: SessionSeq(index),
          time: 100 + index,
          surfaceOp: 'append',
          data: createUserMessage({ content: [{ type: 'text', text }], source: { kind: 'user' } }),
        }))
        const bodyBuf = Buffer.from(events.length > 0 ? `${eventLines(events)}\n` : '', 'utf8')
        const expected = scanLog(Buffer.concat([headerBuf, bodyBuf]))

        const scanner = new SessionLogScanner(headerBuf)
        let offset = 0
        for (const size of cuts) {
          if (offset >= bodyBuf.length) break
          const chunk = Buffer.from(bodyBuf.subarray(offset, offset + size))
          scanner.write(chunk)
          chunk.fill(0)
          offset += size
        }
        if (offset < bodyBuf.length) {
          const tail = Buffer.from(bodyBuf.subarray(offset))
          scanner.write(tail)
          tail.fill(0)
        }

        const actual = scanner.finish()
        expect(actual.committedBytes).toBe(expected.committedBytes)
        expect(actual.inheritedEventCount).toBe(expected.inheritedEventCount)
        expect(actual.events).toEqual(expected.events)
      },
    ), { numRuns: 150 })
  })

  it('scanZstdFrames accepts only magic prefixes as torn one-to-three-byte suffixes', async () => {
    const frame = await compressZstdFrame('complete')
    for (const length of [1, 2, 3]) {
      const prefix = frame.subarray(0, length)
      expect(scanZstdFrames(Buffer.concat([frame, prefix]))).toEqual({
        frames: [{ start: 0, end: frame.length }],
        tornStart: frame.length,
      })
    }

    const nonPrefix = fc.uint8Array({ minLength: 1, maxLength: 3 })
      .filter(bytes => !frame.subarray(0, bytes.length).equals(bytes))
    fc.assert(fc.property(nonPrefix, (suffix) => {
      expect(() => scanZstdFrames(Buffer.concat([frame, suffix])))
        .toThrow(`invalid frame magic at byte ${frame.length}`)
    }), { examples: [[Uint8Array.of(0)], [Uint8Array.of(0x28, 0)], [Uint8Array.of(0x28, 0xb5, 0)]] })
  })

  it('scanZstdFrames locates exact concatenated frames and detects truncated final-frame prefixes', async () => {
    await fc.assert(fc.asyncProperty(
      fc.array(fc.string({ minLength: 1, maxLength: 80 }), { minLength: 1, maxLength: 5 }),
      fc.integer({ min: 1, max: 10_000 }),
      async (payloads, trimSeed) => {
        const frames = await Promise.all(payloads.map(p => compressZstdFrame(p)))
        const combined = Buffer.concat(frames)
        const scan = scanZstdFrames(combined)
        expect(scan.tornStart).toBeUndefined()
        expect(scan.frames.length).toBe(frames.length)

        let expectedStart = 0
        for (let i = 0; i < frames.length; i += 1) {
          const range = scan.frames[i]!
          expect(range.start).toBe(expectedStart)
          expect(range.end).toBe(expectedStart + frames[i]!.length)
          const decoded = await decompressZstdFrame(combined.subarray(range.start, range.end))
          expect(decoded.toString('utf8')).toBe(payloads[i])
          expectedStart = range.end
        }

        // Truncating anywhere strictly inside the final frame reports all earlier frames plus tornStart.
        const lastFrame = frames.at(-1)!
        const cutInsideLast = 1 + (trimSeed % (lastFrame.length - 1))
        const lastStart = combined.length - lastFrame.length
        const torn = scanZstdFrames(combined.subarray(0, lastStart + cutInsideLast))
        expect(torn.frames.length).toBe(frames.length - 1)
        expect(torn.tornStart).toBe(lastStart)
      },
    ), { numRuns: 40 })
  })
})
