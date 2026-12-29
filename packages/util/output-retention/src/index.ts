/**
 * Budget tool output by count or UTF-8 byte length. Omission counts describe
 * the input observed here. Callers report upstream failures separately and
 * own any grouping, spill files, and recovery guidance.
 *
 * @module @deepseek-ai/dsh-output-retention
 */

/**
 * How much content the retainer omitted.
 *
 * `exact` is the normal retainer shape: every unit/byte was observed, so the
 * omitted count is precise. `unknown` is reserved for a caller that omits
 * without a count; the retainers themselves never return it.
 */
export type Omitted =
  | { kind: 'none' }
  | { kind: 'exact'; count: number }
  | { kind: 'unknown' }

/**
 * The caller receives this after each `push()`.
 */
export interface PushDecision {
  /** Did this push avoid discarding any bytes or items, including earlier ones? */
  kept: boolean
  /** Cumulative: has the retainer omitted anything due to the budget yet? */
  truncated: boolean
}

/**
 * Final result for ordered logical units.
 *
 * `seen` means units OBSERVED by the retainer, not necessarily the total in the
 * upstream source. `kept` is `items.length`, surfaced explicitly so a notice
 * formatter need not re-count.
 */
export interface RetainedItems<T> {
  items: T[]
  truncated: boolean
  seen: number
  kept: number
  omitted: Omitted
}

/**
 * Final result for text streams.
 *
 * The returned `text` is safe to hand to a formatter: the retainer adds no
 * tool-specific headers, exit markers, XML tags, or recovery instructions, and
 * `omittedBytes` counts BYTES (not characters or lines) — text retention is
 * byte-oriented for process/body safety. UTF-8 boundaries at each cut are
 * preserved, so `text` never carries a replacement char introduced by the cut
 * itself.
 */
export interface RetainedText {
  text: string
  truncated: boolean
  omittedBytes: Omitted
}

/** Item retention strategy. Only `head` in v1; windows/grouped budgets wait for a second consumer. */
export type ItemRetentionStrategy = {
  /** Keep the first `maxItems` units. Use for `glob`, `grep`, and web sources. */
  kind: 'head'
  maxItems: number
}

/** Text retention strategy: keep a prefix, a suffix, or both, counted in bytes. */
export type TextRetentionStrategy =
  | {
    /** Keep the first `maxBytes` bytes. */
    kind: 'head'
    maxBytes: number
  }
  | {
    /** Keep the final `maxBytes` bytes. Requires reading to the end. */
    kind: 'tail'
    maxBytes: number
  }
  | {
    /** Keep a stable prefix and suffix, omitting the middle. Requires reading to the end. */
    kind: 'headTail'
    headBytes: number
    tailBytes: number
  }

/**
 * A neutral, tool-agnostic description of one retention outcome — the input to
 * {@link formatRetentionNotice}. It carries the mechanical facts (strategy,
 * unit, limit, kept count, {@link Omitted}); the tool supplies the recovery
 * words, because only the tool knows the recovery action ("narrow the pattern",
 * "fetch a more specific URL", "read the spill file").
 */
export interface RetentionNotice {
  /** Tool/scope label, e.g. `grep`, `web_fetch`, `bash stdout`. */
  scope: string
  strategy: 'head' | 'tail' | 'headTail'
  unit: 'items' | 'bytes' | 'chars' | 'lines'
  limit: number | { head: number; tail: number }
  kept: number
  omitted: Omitted
}

/** Assert a budget field is a non-negative integer (the retainer request contract). */
function assertBudget(value: number, name: string): void {
  if (!Number.isInteger(value) || value < 0) {
    throw new Error(`${name} must be a non-negative integer`)
  }
}

/**
 * Bounds an ordered stream of logical units, keeping the first `maxItems`
 * ({@link ItemRetentionStrategy} `head`). `push()` reports, per unit, whether it
 * was kept and whether the retained result is now truncated.
 *
 * Grouping, sorting, path mapping, per-unit preview truncation, and any
 * `incomplete` state stay OUTSIDE the retainer: it counts and keeps, nothing
 * more. The caller pushes prepared logical units and, after {@link finish},
 * groups/sorts the retained subset itself.
 */
export class ItemRetainer<T> {
  private readonly maxItems: number
  private readonly items: T[] = []
  private seen = 0

  /** @param strategy Head strategy: `maxItems` (non-negative integer). */
  constructor(strategy: ItemRetentionStrategy) {
    assertBudget(strategy.maxItems, 'maxItems')
    this.maxItems = strategy.maxItems
  }

  /**
   * Offer one unit. Kept when the retainer is below `maxItems`; otherwise dropped
   * and counted as omitted. Callers keep pushing all observed units, so the final
   * {@link Omitted} count is exact.
   *
   * @param item The prepared logical unit (path, flat match, source).
   * @returns The per-push {@link PushDecision}.
   */
  push(item: T): PushDecision {
    this.seen++
    const kept = this.items.length < this.maxItems
    if (kept) this.items.push(item)
    return { kept, truncated: !kept }
  }

  /**
   * Finalize and report what was kept and omitted.
   *
   * @returns The {@link RetainedItems} snapshot (safe to group/sort downstream).
   */
  finish(): RetainedItems<T> {
    const omitted = this.seen - this.items.length
    return {
      items: this.items.slice(),
      truncated: omitted > 0,
      seen: this.seen,
      kept: this.items.length,
      omitted: omitted > 0 ? { kind: 'exact', count: omitted } : { kind: 'none' },
    }
  }
}

const encoder = new TextEncoder()
const decoder = new TextDecoder() // utf-8, non-fatal: internal malformed bytes → U+FFFD

/**
 * Drop a trailing incomplete UTF-8 sequence so a prefix cut never emits a
 * replacement char at the boundary. Walks back over continuation bytes
 * (`10xxxxxx`) to the lead byte; if fewer bytes follow it than the lead byte's
 * length declares, the sequence is incomplete and is trimmed. A complete tail,
 * or a run too long/short to be a valid lead, is returned untouched (any
 * genuinely malformed interior is left for the decoder to replace).
 */
function trimTrailingPartialUtf8(bytes: Uint8Array): Uint8Array {
  let i = bytes.length - 1
  // Continuation bytes are 0b10xxxxxx; scan back at most 3 (max sequence is 4).
  // Indices are bounds-checked by the loop guard, so the reads are in range.
  while (i >= 0 && ((bytes[i] as number) & 0xc0) === 0x80 && bytes.length - i <= 3) i--
  if (i < 0) return bytes
  const lead = bytes[i] as number
  const expected = lead < 0x80 ? 1 : lead < 0xc2 ? 0 : lead < 0xe0 ? 2 : lead < 0xf0 ? 3 : lead < 0xf5 ? 4 : 0
  // expected 0 → not a lead byte (stray continuation / invalid): leave it.
  if (expected === 0) return bytes
  return bytes.length - i < expected ? bytes.subarray(0, i) : bytes
}

/**
 * Drop leading continuation bytes (`10xxxxxx`) so a suffix cut starts on a
 * lead/ASCII byte instead of mid-codepoint.
 */
function trimLeadingContinuationUtf8(bytes: Uint8Array): Uint8Array {
  let i = 0
  // i < length guards the read.
  while (i < bytes.length && ((bytes[i] as number) & 0xc0) === 0x80) i++
  return bytes.subarray(i)
}

/**
 * Retain a fixed prefix and a rolling suffix in one owned byte buffer.
 * Storage grows with input up to the combined budget. Both cuts preserve
 * complete UTF-8 code points when the middle is omitted.
 */
export class TextRetainer {
  private readonly prefixCap: number
  private readonly suffixCap: number
  private buffer: Uint8Array = new Uint8Array(0)
  private total = 0
  private cursor = 0

  /** @param strategy One {@link TextRetentionStrategy} variant; byte budgets must be non-negative integers. */
  constructor(strategy: TextRetentionStrategy) {
    switch (strategy.kind) {
      case 'head':
        assertBudget(strategy.maxBytes, 'maxBytes')
        this.prefixCap = strategy.maxBytes
        this.suffixCap = 0
        break
      case 'tail':
        assertBudget(strategy.maxBytes, 'maxBytes')
        this.prefixCap = 0
        this.suffixCap = strategy.maxBytes
        break
      case 'headTail':
        assertBudget(strategy.headBytes, 'headBytes')
        assertBudget(strategy.tailBytes, 'tailBytes')
        this.prefixCap = strategy.headBytes
        this.suffixCap = strategy.tailBytes
        break
    }
  }

  /**
   * Append UTF-8 bytes. The caller can immediately reuse the input buffer.
   * @param chunk The next bytes or string in stream order.
   * @returns Whether this push discarded anything and whether the stream has been truncated.
   */
  push(chunk: Uint8Array | string): PushDecision {
    const bytes = typeof chunk === 'string' ? encoder.encode(chunk) : chunk
    const limit = this.prefixCap + this.suffixCap
    const total = this.total + bytes.length
    if (total > this.buffer.length && this.buffer.length < limit) {
      if (this.total === 0 && typeof chunk === 'string' && total <= limit) {
        // The encoder already owns a complete, contiguous first window.
        this.buffer = bytes
        this.total = total
        this.cursor = total === limit ? this.prefixCap : total
        return { kept: true, truncated: false }
      }
      this.grow(total, limit)
    }
    const room = limit - this.cursor
    if (bytes.length <= room) {
      this.buffer.set(bytes, this.cursor)
      this.cursor = bytes.length === room ? this.prefixCap : this.cursor + bytes.length
    } else {
      this.wrap(bytes, room)
    }
    this.total = total
    const truncated = total > limit
    return { kept: !truncated || bytes.length === 0, truncated }
  }

  private grow(total: number, limit: number): void {
    const next = new Uint8Array(Math.min(limit, Math.max(total, this.buffer.length * 2)))
    next.set(this.buffer)
    this.buffer = next
  }

  /** A full replacement resets the cursor. Shorter writes cross the end at most once. */
  private wrap(bytes: Uint8Array, room: number): void {
    if (bytes.length >= this.suffixCap) {
      if (this.cursor < this.prefixCap) {
        this.buffer.set(bytes.subarray(0, this.prefixCap - this.cursor), this.cursor)
      }
      if (this.suffixCap > 0) this.buffer.set(bytes.subarray(bytes.length - this.suffixCap), this.prefixCap)
      this.cursor = this.prefixCap
      return
    }
    const rest = bytes.length - room
    this.buffer.set(new Uint8Array(bytes.buffer, bytes.byteOffset, room), this.cursor)
    this.buffer.set(new Uint8Array(bytes.buffer, bytes.byteOffset + room, rest), this.prefixCap)
    this.cursor = this.prefixCap + rest
  }

  /**
   * Decode adjacent windows together so a code point may span their split.
   * @returns A snapshot counting both omitted middle bytes and partial code points at each cut.
   */
  finish(): RetainedText {
    if (this.total <= this.buffer.length) {
      const text = decoder.decode(this.buffer.subarray(0, this.total))
      return { text, truncated: false, omittedBytes: { kind: 'none' } }
    }

    const prefix = trimTrailingPartialUtf8(this.buffer.subarray(0, this.prefixCap))
    const ring = this.buffer.subarray(this.prefixCap)
    const start = this.cursor - this.prefixCap
    let suffix = ring
    if (start !== 0) {
      suffix = new Uint8Array(ring.length)
      suffix.set(ring.subarray(start))
      suffix.set(ring.subarray(0, start), ring.length - start)
    }
    const kept = trimLeadingContinuationUtf8(suffix)
    return {
      text: decoder.decode(prefix) + decoder.decode(kept),
      truncated: true,
      omittedBytes: { kind: 'exact', count: this.total - prefix.length - kept.length },
    }
  }
}

/**
 * Standardized, false-precision-safe wording for one {@link Omitted} value —
 * the "may standardize omission wording" half the library owns. `exact` prints
 * the count (`Omitted 3 items`); `unknown` prints NO count because the caller
 * did not provide one. `none` is the empty string.
 *
 * @param omitted The omission metadata from a retainer result.
 * @param unit The noun for the omitted quantity (`items`, `bytes`, `chars`, `lines`).
 * @returns A neutral clause (no trailing space), or `''` when nothing was omitted.
 */
export function describeOmitted(omitted: Omitted, unit: RetentionNotice['unit']): string {
  switch (omitted.kind) {
    case 'none':
      return ''
    case 'exact':
      return `Omitted ${omitted.count} ${unit}.`
    case 'unknown':
      return `More ${unit} were omitted.`
  }
}

/**
 * Turn a {@link RetentionNotice} into a one-line footer: the library-owned
 * standardized omission clause ({@link describeOmitted}) followed by the tool's
 * own recovery guidance. The library never owns recovery words — only the tool
 * knows the action ("narrow the pattern", "fetch a more specific URL", "read the
 * spill file") — so `recovery` supplies them and receives the full notice to
 * phrase from (`kept`, `limit`, `omitted`, …). Either half may be empty; the two
 * are joined with a single space.
 *
 * @param notice The neutral retention outcome.
 * @param recovery Tool-supplied guidance builder; receives the notice, returns a sentence (or `''`).
 * @returns The combined footer line.
 */
export function formatRetentionNotice(
  notice: RetentionNotice,
  recovery: (notice: RetentionNotice) => string,
): string {
  return [describeOmitted(notice.omitted, notice.unit), recovery(notice)]
    .filter(part => part.length > 0)
    .join(' ')
}

/**
 * Cap `text` at `maxChars` UTF-16 code units without introducing a lone high
 * surrogate: a cut that lands inside a surrogate pair drops the unpaired half,
 * so the result is one code unit shorter than the cap. An unpaired surrogate is
 * not well-formed text — a strict JSON reader rejects a durable Session log that
 * carries one. An unpaired surrogate `text` already carries is not repaired here.
 *
 * @param text The text to cap.
 * @param maxChars The maximum number of UTF-16 code units to retain.
 * @returns A prefix of `text` no longer than `maxChars`; the cut never introduces a lone high surrogate.
 */
export function truncateWithoutSplittingSurrogatePair(text: string, maxChars: number): string {
  if (text.length <= maxChars) return text
  const capped = text.slice(0, maxChars)
  return /[\uD800-\uDBFF]$/.test(capped) ? capped.slice(0, -1) : capped
}
