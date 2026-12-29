const MAX_EXTERNAL_URL_LENGTH = 4096

function hasDisallowedExternalUrlCharacter(value: string): boolean {
  for (let index = 0; index < value.length; index += 1) {
    const code = value.charCodeAt(index)
    if (code < 0x20 || code === 0x7f || code === 0x5c) return true
  }
  return false
}

/**
 * Parses and validates an untrusted URL before handing it to `shell.openExternal`.
 * Permits only `http:` and `https:` URLs without embedded credentials, control
 * characters, or backslashes, and returns `undefined` instead of throwing on malformed input.
 */
export function parseSafeExternalHttpUrl(raw: string): string | undefined {
  const trimmed = raw.trim()
  if (trimmed.length === 0 || trimmed.length > MAX_EXTERNAL_URL_LENGTH) return undefined
  if (hasDisallowedExternalUrlCharacter(trimmed)) return undefined
  let parsed: URL
  try {
    parsed = new URL(trimmed)
  } catch {
    return undefined
  }
  if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') return undefined
  if (parsed.username !== '' || parsed.password !== '') return undefined
  if (parsed.hostname.length === 0) return undefined
  return parsed.href
}
