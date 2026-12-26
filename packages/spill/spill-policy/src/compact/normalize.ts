/** Terminal-control cleanup for collected tool output text. @module @deepseek-ai/dsh-spill-policy/compact/normalize */

/** A line feed alone preserves the input. */
const TRIGGER = /[\x07\b\r\x1b\x90\x98\x9b-\x9f]/

/** Consume an ESC or C1 control, leaving a malformed sequence's first ordinary character for the caller. */
function skipControl(text: string, start: number): number {
  let code = text.charCodeAt(start)
  let index = start + 1
  if (code === 0x1b) {
    const next = text.charCodeAt(index)
    if (next >= 0x40 && next <= 0x5f) {
      // The seven-bit spelling of a C1 control is ESC followed by its code minus 0x40.
      code = next + 0x40
      index++
    } else {
      while (text.charCodeAt(index) >= 0x20 && text.charCodeAt(index) <= 0x2f) index++
      const final = text.charCodeAt(index)
      return final >= 0x30 && final <= 0x7e ? index + 1 : index
    }
  }
  if (code === 0x9b) {
    while (text.charCodeAt(index) >= 0x30 && text.charCodeAt(index) <= 0x3f) index++
    while (text.charCodeAt(index) >= 0x20 && text.charCodeAt(index) <= 0x2f) index++
    const final = text.charCodeAt(index)
    return final >= 0x40 && final <= 0x7e ? index + 1 : index
  }
  if (code === 0x9d || code === 0x90 || code === 0x98 || code === 0x9e || code === 0x9f) {
    // OSC also accepts BEL. A line break ends an unterminated string and belongs to the output.
    while (index < text.length) {
      const unit = text.charCodeAt(index)
      if (unit === 0x9c || (code === 0x9d && unit === 0x07)) return index + 1
      if (unit === 0x1b && text.charCodeAt(index + 1) === 0x5c) return index + 2
      if (unit === 0x0a || unit === 0x0d) break
      index++
    }
  }
  return index
}

/** Erase a single code point within the last uninterrupted text span. */
function backspace(line: string[]): void {
  const last = line.pop()
  if (last === undefined) return
  const cut = last.length - 1
  const previous = last.charCodeAt(cut - 1)
  const current = last.charCodeAt(cut)
  const pair = previous >= 0xd800 && previous <= 0xdbff && current >= 0xdc00 && current <= 0xdfff
  const end = pair ? cut - 1 : cut
  if (end > 0) line.push(last.slice(0, end))
}

/**
 * Strip terminal controls and keep the last nonempty carriage-return frame of each line.
 * Plain runs stay together so storage scales with control sequences and lines.
 * @param text - raw output text captured from a tool.
 * @returns cleaned text, or the original string when no control needs processing.
 */
export function stripTerminalControl(text: string): string {
  if (!TRIGGER.test(text)) return text

  // CSI-only output can be stripped in bulk. Backspaces and control strings need the original spans.
  const plain = text.replace(/(?:\x1b\[|\x9b)[0-?]*[ -/]*[@-~]?/g, '')
  if (!TRIGGER.test(plain)) return plain

  const control = /[\x07\b\n\r\x1b\x90\x98\x9b-\x9f]/g
  const out: string[] = []
  const line: string[] = []
  let lastFrame = ''
  let start = 0
  while (start < text.length) {
    control.lastIndex = start
    if (!control.test(text)) break
    const index = control.lastIndex - 1
    if (index > start) line.push(text.slice(start, index))
    const code = text.charCodeAt(index)
    if (code === 0x08) {
      backspace(line)
    } else if (code === 0x0d) {
      if (line.length > 0) lastFrame = line.join('')
      line.length = 0
    } else if (code === 0x0a) {
      out.push(line.length > 0 ? line.join('') : lastFrame, '\n')
      line.length = 0
      lastFrame = ''
    } else {
      control.lastIndex = skipControl(text, index)
    }
    start = control.lastIndex
  }
  if (start < text.length) line.push(text.slice(start))
  out.push(line.length > 0 ? line.join('') : lastFrame)
  return out.join('')
}
