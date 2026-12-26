/**
 * Algebraic property tests for session-query filters and literal text search compilation.
 */

import fc from 'fast-check'
import { describe, expect, it } from 'vitest'
import { brandString } from '@deepseek-ai/dsh-brand'
import { buildSessionHeader, SESSION_FORMAT_VERSION, SessionSeq, type SessionId } from '@deepseek-ai/dsh-session'
import {
  compileSessionTextFilter,
  filterSessionEventDocuments,
  filterSessionResults,
  materializeSessionEventResultFilters,
  materializeSessionResultFilters,
} from '../src/filters.ts'
import { assertSessionHeadersCompatible } from '../src/sources.ts'
import type {
  SessionEventResultFilter,
  SessionEventSearchDocument,
  SessionEventSurface,
  SessionRecord,
  SessionResultFilter,
} from '../src/types.ts'

const idPool = ['s1', 's2', 's3', 's4'] as const
const cwdPool = ['/a', '/b', undefined] as const
const parentPool = ['p1', 'p2', undefined] as const

const sessionRecordArb: fc.Arbitrary<SessionRecord> = fc.record({
  id: fc.constantFrom(...idPool),
  createdAt: fc.integer({ min: 0, max: 100 }),
  cwd: fc.constantFrom(...cwdPool),
  parentSession: fc.constantFrom(...parentPool),
  live: fc.boolean(),
  persisted: fc.boolean(),
}).map(({ id, createdAt, cwd, parentSession, live, persisted }) => ({
  header: {
    version: SESSION_FORMAT_VERSION,
    id: brandString<SessionId>(id),
    createdAt,
    ...(cwd === undefined ? {} : { cwd }),
    ...(parentSession === undefined ? {} : { parentSession: brandString<SessionId>(parentSession) }),
    isSeeded: false,
  },
  live,
  persisted,
}))

const boundArb = fc.option(fc.integer({ min: 0, max: 100 }), { nil: undefined })
const rangeArb = fc.tuple(boundArb, boundArb).map(([a, b]) => (
  a !== undefined && b !== undefined && a > b
    ? { from: b, to: a }
    : { ...(a === undefined ? {} : { from: a }), ...(b === undefined ? {} : { to: b }) }
))

const sessionFilterArb: fc.Arbitrary<SessionResultFilter> = fc.oneof(
  fc.array(fc.constantFrom(...idPool).map(id => brandString<SessionId>(id)), { maxLength: 3 })
    .map(values => ({ kind: 'id' as const, values })),
  fc.array(fc.constantFrom('/a', '/b', null), { maxLength: 3 })
    .map(values => ({ kind: 'cwd' as const, values })),
  fc.array(fc.constantFrom('p1', 'p2', null).map(v => v === null ? null : brandString<SessionId>(v)), { maxLength: 3 })
    .map(values => ({ kind: 'parent' as const, values })),
  rangeArb.map(range => ({ kind: 'created-at' as const, ...range })),
  fc.array(fc.constantFrom<'live' | 'persisted'>('live', 'persisted'), { maxLength: 3 })
    .map(values => ({ kind: 'availability' as const, values })),
)

const eventDocArb: fc.Arbitrary<SessionEventSearchDocument> = fc.record({
  sessionId: fc.constantFrom(...idPool).map(id => brandString<SessionId>(id)),
  seq: fc.integer({ min: 0, max: 50 }).map(SessionSeq),
  type: fc.constantFrom<'user/message' | 'assistant/message' | 'tool/result'>('user/message', 'assistant/message', 'tool/result'),
  time: fc.integer({ min: 0, max: 100 }),
  surface: fc.constantFrom<SessionEventSurface>('current', 'shadowed', 'log-only'),
  text: fc.string({ maxLength: 30 }),
})

const eventFilterArb: fc.Arbitrary<SessionEventResultFilter> = fc.oneof(
  rangeArb.map(range => ({ kind: 'seq' as const, ...range })),
  rangeArb.map(range => ({ kind: 'time' as const, ...range })),
  fc.array(fc.constantFrom<'user/message' | 'assistant/message' | 'tool/result'>('user/message', 'assistant/message', 'tool/result'), { maxLength: 3 })
    .map(values => ({ kind: 'type' as const, values })),
  fc.array(fc.constantFrom<SessionEventSurface>('current', 'shadowed', 'log-only'), { maxLength: 3 })
    .map(values => ({ kind: 'surface' as const, values })),
  fc.string({ minLength: 1, maxLength: 8 }).filter(s => s.trim().length > 0)
    .map(text => ({ kind: 'text' as const, text })),
)

it.each([
  [{ origin: 'subagent' }, { origin: 'side' }],
  [{ agentPreset: 'default' }, { agentPreset: 'minimal' }],
] as const)('rejects conflicting session source headers %j and %j', (first, second) => {
  const header = buildSessionHeader(brandString<SessionId>('source'))
  expect(() => {
    assertSessionHeadersCompatible({ ...header, ...first }, { ...header, ...second })
  }).toThrow(expect.objectContaining({ code: 'SESSION_QUERY_SOURCE_CONFLICT' }))
})

describe('session-query filter properties', () => {
  it('session filters satisfy idempotence, commutativity, conjunctive decomposition, and empty-list annihilation', () => {
    fc.assert(fc.property(
      fc.array(sessionRecordArb, { maxLength: 20 }),
      sessionFilterArb,
      sessionFilterArb,
      (records, f1, f2) => {
        const both = filterSessionResults(records, [f1, f2])
        // Idempotence
        expect(filterSessionResults(both, [f1, f2])).toEqual(both)
        // Commutativity of AND clauses
        expect(filterSessionResults(records, [f2, f1])).toEqual(both)
        // Conjunctive decomposition
        expect(filterSessionResults(filterSessionResults(records, [f1]), [f2])).toEqual(both)
        // Empty-list annihilation
        expect(filterSessionResults(records, [{ kind: 'id', values: [] }])).toEqual([])
        expect(filterSessionResults(records, [{ kind: 'availability', values: [] }])).toEqual([])
      },
    ), { numRuns: 200 })
  })

  it('event filters satisfy idempotence, commutativity, and conjunctive decomposition', () => {
    fc.assert(fc.property(
      fc.array(eventDocArb, { maxLength: 20 }),
      eventFilterArb,
      eventFilterArb,
      (docs, f1, f2) => {
        const both = filterSessionEventDocuments(docs, [f1, f2])
        expect(filterSessionEventDocuments(both, [f1, f2])).toEqual(both)
        expect(filterSessionEventDocuments(docs, [f2, f1])).toEqual(both)
        expect(filterSessionEventDocuments(filterSessionEventDocuments(docs, [f1]), [f2])).toEqual(both)
      },
    ), { numRuns: 200 })
  })

  it('materializeSessionResultFilters and materializeSessionEventResultFilters detach caller arrays', () => {
    fc.assert(fc.property(
      fc.array(sessionFilterArb, { minLength: 1, maxLength: 4 }),
      fc.array(eventFilterArb, { minLength: 1, maxLength: 4 }),
      (sFilters, eFilters) => {
        const sCopy = structuredClone(sFilters)
        const eCopy = structuredClone(eFilters)
        const sMat = materializeSessionResultFilters(sFilters)
        const eMat = materializeSessionEventResultFilters(eFilters)

        for (const f of sFilters) {
          if ('values' in f) (f.values as Array<string | null>).length = 0
        }
        for (const f of eFilters) {
          if ('values' in f) (f.values as string[]).length = 0
        }
        expect(sMat).toEqual(sCopy)
        expect(eMat).toEqual(eCopy)
      },
    ), { numRuns: 100 })
  })

  it('compileSessionTextFilter escapes regex metacharacters and matches literal tokens case-insensitively', () => {
    const tokenArb = fc.string({ minLength: 1, maxLength: 12 })
      .map(s => s.replace(/\s+/gu, ''))
      .filter(s => s.length > 0)
    const regexMetaArb = fc.array(
      fc.oneof(tokenArb, fc.constantFrom('.*', '[a-z]+', '(foo|bar)', '^$', '\\d+', 'a?b+c*')),
      { minLength: 1, maxLength: 4 },
    )

    fc.assert(fc.property(
      regexMetaArb,
      fc.string({ maxLength: 10 }),
      fc.string({ maxLength: 10 }),
      (tokens, prefix, suffix) => {
        const query = `  ${tokens.join('   \t\n ')}  `
        const pattern = compileSessionTextFilter(query)
        const haystack = `${prefix}${tokens.join('\n  ')}${suffix}`
        expect(pattern.test(haystack)).toBe(true)
        expect(pattern.test(tokens.join(' ').toUpperCase())).toBe(true)
      },
    ), { numRuns: 200 })
  })
})
