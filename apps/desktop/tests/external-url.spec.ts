import { describe, expect, it } from 'vitest'
import { parseSafeExternalHttpUrl } from '../src/external-url.ts'

describe('parseSafeExternalHttpUrl', () => {
  it('accepts standard http and https URLs', () => {
    expect(parseSafeExternalHttpUrl('https://example.com/docs?q=1')).toBe('https://example.com/docs?q=1')
    expect(parseSafeExternalHttpUrl('http://127.0.0.1:8080/health')).toBe('http://127.0.0.1:8080/health')
  })

  it('rejects dangerous schemes, malformed input, credentials, backslashes, and control characters', () => {
    const rejected = [
      '',
      'not a url',
      'file:///C:/Windows/System32/cmd.exe',
      'javascript:alert(1)',
      'data:text/html,<script>alert(1)</script>',
      'ms-msdt:/id',
      'search-ms:query=secret',
      'https://user:pass@example.com/',
      'https://user@example.com/',
      'https://example.com/a\\b',
      'https://example.com/a\nb',
      'https://example.com/' + 'a'.repeat(4100),
    ]
    for (const candidate of rejected) {
      expect(parseSafeExternalHttpUrl(candidate), candidate).toBeUndefined()
    }
  })
})
