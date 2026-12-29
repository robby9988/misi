import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { childEnv } from '../src/spawn.ts'

beforeEach(() => {
  for (const name of Object.keys(process.env)) {
    if (/^GIT_CONFIG_(?:COUNT$|KEY_|VALUE_)/i.test(name)) vi.stubEnv(name, undefined)
  }
  vi.stubEnv('Git_Config_Count', '1')
  vi.stubEnv('git_config_key_0', 'http.extraHeader')
  vi.stubEnv('GIT_CONFIG_VALUE_0', 'Authorization: inherited')
})

afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllEnvs()
})

function indexed(env: NodeJS.ProcessEnv): Record<string, string | undefined> {
  return Object.fromEntries(Object.entries(env).filter(([name]) => /^GIT_CONFIG_(?:COUNT$|KEY_|VALUE_)/i.test(name)))
}

describe('childEnv Git indexed configuration', () => {
  it.each(['linux', 'win32'] as const)('applies explicit Git configuration after scrubbing on %s', (platform) => {
    vi.spyOn(process, 'platform', 'get').mockReturnValue(platform)
    expect(indexed(childEnv())).toEqual({})
    const explicit = {
      GIT_CONFIG_COUNT: '1',
      GIT_CONFIG_KEY_0: 'user.name',
      GIT_CONFIG_VALUE_0: 'Forwarded',
    }
    expect(indexed(childEnv(explicit))).toEqual(explicit)
    expect(indexed(childEnv({ GIT_CONFIG_COUNT: '0' }))).toEqual({ GIT_CONFIG_COUNT: '0' })
    expect(indexed(childEnv({ ...explicit, GIT_CONFIG_COUNT: undefined })))
      .toEqual({ ...explicit, GIT_CONFIG_COUNT: undefined })
  })
})
