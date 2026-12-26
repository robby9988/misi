import fc from 'fast-check'
import { describe, expect, it } from 'vitest'
import type { SpillLocator } from '@deepseek-ai/dsh-spill'
import { brandString } from '@deepseek-ai/dsh-brand'
import { formatSpillNotice, hasSpillNotice } from '../src/notice.ts'

const ref = { locator: brandString<SpillLocator>('/spill/output.txt'), retrievalHint: 'Read the file.' }

describe('persisted spill notice', () => {
  it('preserves the historical spelling independently of the formatter', () => {
    const historical = '(Omitted 50000 bytes. Full formatted result stored at: /spill/output.txt. Read the file.)'
    expect(formatSpillNotice({ kind: 'exact', count: 50000 }, ref)).toBe(historical)
    expect(hasSpillNotice(historical)).toBe(true)
    expect(hasSpillNotice(`failed\n[exit code: 7]\n\n${historical}`)).toBe(true)
  })

  it('recognizes every omission form with arbitrary locator and retrieval text', () => {
    const omissions = fc.oneof(
      fc.constant({ kind: 'none' } as const),
      fc.constant({ kind: 'unknown' } as const),
      fc.nat().map(count => ({ kind: 'exact' as const, count })),
    )
    const opaque = fc.array(fc.oneof(fc.string(), fc.constantFrom('报告', '\n\n(', '. ', ')'))).map(parts => parts.join(''))
    fc.assert(fc.property(omissions, fc.nat(), opaque, opaque, (omitted, images, name, guidance) => {
      const notice = formatSpillNotice(omitted, {
        locator: brandString<SpillLocator>('/spill/' + name), retrievalHint: 'Read ' + guidance,
      }, images)
      expect(hasSpillNotice(notice)).toBe(true)
      expect(hasSpillNotice(`preview\n\n${notice}`)).toBe(true)
    }), { examples: [[{ kind: 'exact', count: 0 }, 0, '报告 (1).txt', 'it.\n\n(additional guidance)']] })
  })

  it('reports whole-image omissions while recognizing historical text-only notices', () => {
    const notice = formatSpillNotice({ kind: 'exact', count: 12 }, ref, 2)
    expect(notice).toContain('Omitted 12 bytes. Omitted 2 images.')
    expect(hasSpillNotice(notice)).toBe(true)
    expect(hasSpillNotice(notice.replace('2 images', '02 images'))).toBe(false)
    expect(hasSpillNotice(notice.replace('2 images', '9007199254740992 images'))).toBe(false)
  })

  it('keeps locator and retrieval text opaque, including parentheses and newlines', () => {
    const notice = formatSpillNotice({ kind: 'exact', count: 42 }, {
      locator: brandString<SpillLocator>('/spill/报告 (1).txt'), retrievalHint: 'Read it.\n\n(additional guidance)',
    })
    expect(hasSpillNotice(notice)).toBe(true)
    expect(hasSpillNotice(`preview\n\n${notice}`)).toBe(true)
  })

  it('scans repeated non-notice prefixes without losing the final notice', () => {
    const prefix = '\n\n(ordinary output'.repeat(20000)
    expect(hasSpillNotice(prefix + ')')).toBe(false)
    const notice = formatSpillNotice({ kind: 'exact', count: 42 }, ref)
    expect(hasSpillNotice(prefix + '\n\n' + notice)).toBe(true)
  })

  it('rejects ordinary, partial, non-final, and malformed notice text', () => {
    const notice = formatSpillNotice({ kind: 'exact', count: 42 }, ref)
    for (const text of [
      '', 'ordinary output)', '(ordinary output)', '\n\n(ordinary output)', 'prefix' + notice,
      notice.slice(0, -1), notice + '\nother output',
      notice.replace('42', '-1'), notice.replace('42', '1.5'), notice.replace('42', '0042'),
      notice.replace('Omitted', 'Ignored'), notice.replace('. Read the file.', ''),
    ]) expect(hasSpillNotice(text)).toBe(false)
  })
})
