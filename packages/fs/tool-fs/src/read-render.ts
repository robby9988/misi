/**
 * Pure read presentation: turn provider-decoded text into a bounded, line-numbered window and
 * model-facing envelope. Chunk scanning caps the current line, so even one newline-free giant
 * line cannot grow memory without bound.
 * @module @deepseek-ai/dsh-tool-fs/read-render
 */

import { isUtf8 } from 'node:buffer'
import { FsError } from '@deepseek-ai/dsh-fs'

/** Default maximum characters returned for a single line (the `readMaxLineLength` config). */
export const READ_MAX_LINE_LENGTH = 2000

/** Default maximum bytes returned for selected file lines (the `readMaxBytes` config). */
export const READ_MAX_BYTES = 50 * 1024

/** V8 SlicedString minimum length; shorter slices are already copied into independent strings. */
const V8_SLICED_STRING_MIN_LENGTH = 13

/** Prefix length inspected for NUL bytes when validating raw file bytes as text. */
const BINARY_SAMPLE_BYTES = 8192

/** Resolved read window. The consumer applies its defaults/caps before calling. */
export interface ReadWindow {
  /** 1-based first line to return. */
  offset: number
  /** Maximum number of lines to return. */
  limit: number
  /** Maximum characters returned for a single line; overflow is truncated with a suffix. */
  maxLineLength: number
  /** Maximum bytes of selected output; overflow stops the scan and marks `truncatedByBytes`. */
  maxBytes: number
}

/** One line returned from a text file. */
export interface FileTextLine {
  /** 1-based line number in the file. */
  number: number
  /** Line text without its trailing newline; from {@link buildWindow}, it references no string larger than one input chunk. */
  text: string
}

/** The windowed result {@link buildWindow} produces from a file's decoded text. */
export interface WindowResult {
  /** Returned lines, already numbered. */
  lines: FileTextLine[]
  /** Exact total line count in the file. */
  totalLines: number
  /** Whether selected output hit the byte cap. */
  truncatedByBytes: boolean
}

/** Outcome of a bounded text read — what {@link formatReadOutput} renders. */
export interface FileReadOutcome {
  /** 1-based first line requested. */
  offset: number
  /** Returned lines, already numbered. */
  lines: FileTextLine[]
  /** Exact total line count in the file. */
  totalLines: number
  /** Whether selected output hit the byte cap. */
  truncatedByBytes?: true
}

interface WindowAccumulator {
  lines: FileTextLine[]
  totalLines: number
  outputBytes: number
  truncatedByBytes: boolean
}

function newAccumulator(): WindowAccumulator {
  return { lines: [], totalLines: 0, outputBytes: 0, truncatedByBytes: false }
}

function acceptLine(acc: WindowAccumulator, rawLine: string, request: ReadWindow, detach: boolean): void {
  acc.totalLines += 1
  const truncated = rawLine.length > request.maxLineLength
  const base = truncated ? rawLine.substring(0, request.maxLineLength) : rawLine
  const suffix = truncated ? `... (line truncated to ${request.maxLineLength} chars)` : ''
  const bytes = Buffer.byteLength(base, 'utf8') + suffix.length + (acc.lines.length > 0 ? 1 : 0)
  if (acc.outputBytes + bytes > request.maxBytes) {
    acc.truncatedByBytes = true
    return
  }
  acc.outputBytes += bytes
  // A slice >= 13 chars keeps its whole chunk alive in V8, so detach it once; a UTF-16LE round trip keeps lone surrogates.
  const detached = detach && base.length >= V8_SLICED_STRING_MIN_LENGTH
    ? Buffer.from(base, 'utf16le').toString('utf16le')
    : base
  acc.lines.push({ number: acc.totalLines, text: truncated ? `${detached}${suffix}` : detached })
}

function stripCarriageReturn(line: string): string {
  return line.endsWith('\r') ? line.slice(0, -1) : line
}

function finish(acc: WindowAccumulator, request: ReadWindow, displayPath: string): WindowResult {
  if (!acc.truncatedByBytes && request.offset > acc.totalLines && !(acc.totalLines === 0 && request.offset === 1)) {
    throw new FsError(`offset ${request.offset} is out of range for "${displayPath}" (${acc.totalLines} lines)`, 'FS_NOT_FOUND')
  }
  return { lines: acc.lines, totalLines: acc.totalLines, truncatedByBytes: acc.truncatedByBytes }
}

/**
 * Build one window from streamed or whole-file chunks, enforcing line and byte caps while still
 * scanning to an exact total line count, and throwing `FS_NOT_FOUND` when the requested offset is
 * past EOF.
 * @param chunks - decoded text chunks in file order; chunk boundaries carry no meaning. A kept line
 *   that is a whole chunk is returned as that chunk, so a chunk must not be a substring of a larger string.
 * @param request - the resolved window; the caller has already applied its defaults and caps.
 * @param displayPath - the caller-facing path used in the offset-out-of-range error.
 * @returns the numbered window lines, the total line count seen, and the byte-cap truncation flag.
 */
export async function buildWindow(
  chunks: AsyncIterable<string> | Iterable<string>,
  request: ReadWindow,
  displayPath: string,
): Promise<WindowResult> {
  const acc = newAccumulator()
  // Two chars past the truncation point still prove a line overflows after a trailing `\r` is stripped.
  const lineBufferCap = request.maxLineLength + 2
  const state = { lineBuffer: '', lineHasText: false, lineHasSlice: false }

  // Only lines the window still wants are collected, up to the truncation point.
  function appendToLineBuffer(chunk: string, start: number, end: number): void {
    const stop = Math.min(end, start + lineBufferCap - state.lineBuffer.length)
    if (stop <= start) return
    if (start === 0 && stop === chunk.length) {
      state.lineBuffer += chunk
    } else {
      state.lineBuffer += chunk.slice(start, stop)
      if (stop - start >= V8_SLICED_STRING_MIN_LENGTH) state.lineHasSlice = true
    }
  }

  function processChunk(chunk: string): void {
    const len = chunk.length
    if (len === 0) return
    let pos = 0

    // Phase 1: fast-skip lines before `offset` without slicing or per-line helper calls.
    if (acc.totalLines + 1 < request.offset) {
      let remaining = request.offset - 1 - acc.totalLines
      while (remaining > 0 && pos < len) {
        const nl = chunk.indexOf('\n', pos)
        if (nl === -1) {
          state.lineHasText = true
          return
        }
        acc.totalLines += 1
        remaining -= 1
        state.lineHasText = false
        pos = nl + 1
      }
    }

    // Phase 2: collect lines inside `[offset, offset + limit)` until the byte or line cap hits.
    while (pos < len && !acc.truncatedByBytes && acc.lines.length < request.limit) {
      const nl = chunk.indexOf('\n', pos)
      if (nl === -1) {
        appendToLineBuffer(chunk, pos, len)
        state.lineHasText = true
        return
      }
      if (state.lineBuffer.length === 0) {
        const end = nl > pos && chunk.charCodeAt(nl - 1) === 13 ? nl - 1 : nl
        const stop = Math.min(end, pos + request.maxLineLength + 1)
        acceptLine(acc, chunk.slice(pos, stop), request, stop - pos >= V8_SLICED_STRING_MIN_LENGTH)
      } else {
        appendToLineBuffer(chunk, pos, nl)
        acceptLine(acc, stripCarriageReturn(state.lineBuffer), request, state.lineHasSlice)
        state.lineBuffer = ''
        state.lineHasSlice = false
      }
      state.lineHasText = false
      pos = nl + 1
    }

    // Phase 3: fast-count remaining lines after the window without slicing.
    while (pos < len) {
      const nl = chunk.indexOf('\n', pos)
      if (nl === -1) {
        state.lineHasText = true
        return
      }
      acc.totalLines += 1
      state.lineHasText = false
      pos = nl + 1
    }
  }

  if (Symbol.iterator in chunks) {
    for (const chunk of chunks) processChunk(chunk)
  } else {
    for await (const chunk of chunks) processChunk(chunk)
  }
  if (state.lineHasText) {
    if (!acc.truncatedByBytes && acc.totalLines + 1 >= request.offset && acc.lines.length < request.limit) {
      acceptLine(acc, stripCarriageReturn(state.lineBuffer), request, state.lineHasSlice)
    } else {
      acc.totalLines += 1
    }
  }
  return finish(acc, request, displayPath)
}

/**
 * Validate raw UTF-8 bytes and build one line window by scanning newline bytes directly,
 * decoding only the lines selected by `[request.offset, request.offset + request.limit)`.
 * Rejects NUL-byte binary prefixes and invalid UTF-8 with `FS_NOT_TEXT` to match provider text reads.
 * @param bytes - complete file bytes.
 * @param request - the resolved window; the caller has already applied its defaults and caps.
 * @param displayPath - the caller-facing path used in error diagnostics.
 * @returns the numbered window lines, the exact total line count, and the byte-cap truncation flag.
 */
export function buildWindowFromBytes(
  bytes: Uint8Array,
  request: ReadWindow,
  displayPath: string,
): WindowResult {
  if (bytes.subarray(0, BINARY_SAMPLE_BYTES).includes(0)) {
    throw new FsError(`cannot read "${displayPath}": binary file`, 'FS_NOT_TEXT')
  }
  if (!isUtf8(bytes)) {
    throw new FsError(`cannot read "${displayPath}": invalid UTF-8 text`, 'FS_NOT_TEXT')
  }
  const buf = Buffer.isBuffer(bytes) ? bytes : Buffer.from(bytes.buffer, bytes.byteOffset, bytes.byteLength)
  const len = buf.length
  // Match TextDecoder('utf-8') default behavior by stripping a leading UTF-8 BOM.
  let pos = len >= 3 && buf[0] === 0xef && buf[1] === 0xbb && buf[2] === 0xbf ? 3 : 0
  const acc = newAccumulator()

  // Phase 1: fast-skip lines before `offset` by scanning LF bytes without decoding.
  while (pos < len && acc.totalLines + 1 < request.offset) {
    const nl = buf.indexOf(0x0a, pos)
    if (nl === -1) {
      acc.totalLines += 1
      pos = len
      break
    }
    acc.totalLines += 1
    pos = nl + 1
  }

  // Phase 2: decode only the lines inside the window. Every UTF-16 code unit takes at most 3 UTF-8 bytes
  // (astral pairs take 4 bytes for 2 code units), so backing off at most 3 continuation bytes from
  // (maxLineLength + 1) * 3 + 3 still yields at least maxLineLength + 1 UTF-16 code units.
  const maxDecodedBytes = (request.maxLineLength + 1) * 3 + 3
  while (pos < len && !acc.truncatedByBytes && acc.lines.length < request.limit) {
    const nl = buf.indexOf(0x0a, pos)
    const lineEnd = nl === -1 ? len : nl
    const contentEnd = lineEnd > pos && buf[lineEnd - 1] === 0x0d ? lineEnd - 1 : lineEnd
    let rawLine: string
    if (contentEnd - pos > maxDecodedBytes) {
      let cut = pos + maxDecodedBytes
      while ((buf.readUInt8(cut) & 0xc0) === 0x80) cut -= 1
      rawLine = buf.toString('utf8', pos, cut)
    } else {
      rawLine = buf.toString('utf8', pos, contentEnd)
    }
    acceptLine(acc, rawLine, request, false)
    pos = nl === -1 ? len : nl + 1
  }

  // Phase 3: fast-count remaining lines after the window by scanning LF bytes without decoding.
  while (pos < len) {
    const nl = buf.indexOf(0x0a, pos)
    acc.totalLines += 1
    if (nl === -1) break
    pos = nl + 1
  }

  return finish(acc, request, displayPath)
}

/**
 * Format a read outcome as one OpenCode-style line-numbered text block body.
 * @param displayPath - the backend-resolved path rendered in the envelope's `<path>` element.
 * @param outcome - the windowed read to render.
 * @returns the model-facing envelope: numbered lines plus a continuation or end-of-file footer.
 */
export function formatReadOutput(displayPath: string, outcome: FileReadOutcome): string {
  const endLine = outcome.lines.at(-1)?.number ?? Math.max(0, outcome.offset - 1)
  let footer: string
  if (outcome.truncatedByBytes) {
    footer = `(Output capped. Showing lines ${outcome.offset}-${endLine}. Use offset=${endLine + 1} to continue.)`
  } else if (endLine < outcome.totalLines) {
    footer = `(Showing lines ${outcome.offset}-${endLine} of ${outcome.totalLines}. Use offset=${endLine + 1} to continue.)`
  } else {
    footer = `(End of file - total ${outcome.totalLines} lines)`
  }
  const body = outcome.lines.length > 0
    ? `${outcome.lines.map(line => `${line.number}: ${line.text}`).join('\n')}\n\n${footer}`
    : footer
  return `<path>${displayPath}</path>
<type>file</type>
<content>
${body}
</content>`
}

/**
 * Derive the persisted `lang` hint from a read path's file extension. The shared
 * table in `@deepseek-ai/dsh-util-code-language` owns the recognized suffixes and
 * the path rules (both separators, a leading dot as the extension separator, and
 * prototype-key safety); `readLangHintForPath` projects the read card's short ids
 * over it, so a suffix whose value a recorded session already holds keeps it
 * byte-identical while every other suffix uses its language's short name.
 * @param path - the model-facing path the read reported.
 * @returns the persisted language hint, or `undefined` when the extension maps to none.
 */
export { readLangHintForPath as langFromPath } from '@deepseek-ai/dsh-util-code-language'

/**
 * The `read` tool's private `tool/result` `meta` payload: the structured
 * line-numbered window a capable UI renders as a code view. Attached opaquely (as
 * `unknown`) on the tool result and persisted with the session log — it must be
 * JSON-serializable (the session validates this at `append`), so `presentResult`
 * reproduces the read card on replay when the raw structured output is no longer
 * on the wire. The producing tool owns and narrows this opaque shape.
 */
export interface FsReadMeta {
  /** The read file's model-facing path. */
  path: string
  /** The 1-based first line the window requested, kept even when `lines` is empty. */
  offset: number
  /** The returned window's lines, each keeping its file line number. */
  lines: FileTextLine[]
  /** Exact total line count in the file. */
  totalLines: number
  /** Syntax-highlighting language hint from the extension, or omitted for plain text. */
  lang?: string
}

/**
 * Whether `value` is a valid {@link FileTextLine} (defensive narrowing from
 * opaque `meta`). `number` must be a 1-based integer line number, since a card
 * rendered from a zero, fractional, or non-finite line number would violate the
 * 1-based numbering contract the read window promises.
 */
function isFileTextLine(value: unknown): value is FileTextLine {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return false
  const { number, text } = value as Record<string, unknown>
  return typeof number === 'number' && Number.isInteger(number) && number >= 1 && typeof text === 'string'
}

/**
 * Narrow opaque live or replayed result metadata to a structured read window.
 * Malformed metadata returns `undefined` so presentation can fall back to the
 * generic text card instead of throwing during replay. Beyond shape, the
 * semantic contract of a read window is enforced against replayed JSON that is
 * well-typed but out of range: `offset` must be a 1-based integer, `totalLines`
 * must be a non-negative integer, each line number must be a 1-based integer no
 * less than `offset`, the line numbers must strictly increase, and no line number
 * may exceed `totalLines`. Any violation declines to the generic fallback rather
 * than emitting a card that misnumbers or overcounts.
 * @param meta - result metadata.
 * @returns the validated read window, or `undefined` for absent, malformed, or semantically invalid data.
 */
export function readMetaFromMeta(meta: unknown): FsReadMeta | undefined {
  if (typeof meta !== 'object' || meta === null || Array.isArray(meta)) return undefined
  const { path, offset, lines, totalLines, lang } = meta as Record<string, unknown>
  if (typeof path !== 'string' || typeof totalLines !== 'number' || typeof offset !== 'number') return undefined
  if (!Number.isInteger(offset) || offset < 1) return undefined
  if (!Number.isInteger(totalLines) || totalLines < 0) return undefined
  if (!Array.isArray(lines) || !lines.every(isFileTextLine)) return undefined
  if (lang !== undefined && typeof lang !== 'string') return undefined
  let previous = offset - 1
  for (const { number } of lines) {
    if (number <= previous || number > totalLines) return undefined
    previous = number
  }
  return { path, offset, lines, totalLines, ...lang === undefined ? {} : { lang } }
}
