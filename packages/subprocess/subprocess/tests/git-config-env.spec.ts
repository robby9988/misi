import { spawnSync } from 'node:child_process'
import { tmpdir } from 'node:os'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { scrubbedParentEnv } from '../src/index.ts'

let saved: Record<string, string | undefined> = {}

function isGitName(name: string): boolean {
  return name.toUpperCase().startsWith('GIT_')
}

function gitEnv(env: Readonly<Record<string, string | undefined>>): Record<string, string> {
  const result: Record<string, string> = {}
  for (const [name, value] of Object.entries(env)) {
    if (isGitName(name) && value !== undefined) result[name] = value
  }
  return result
}

beforeEach(() => {
  saved = Object.fromEntries(Object.entries(process.env).filter(([name]) => isGitName(name)))
  for (const name of Object.keys(saved)) Reflect.deleteProperty(process.env, name)
})

afterEach(() => {
  for (const name of Object.keys(process.env)) {
    if (isGitName(name)) Reflect.deleteProperty(process.env, name)
  }
  for (const [name, value] of Object.entries(saved)) {
    if (value !== undefined) process.env[name] = value
  }
})

function runGit(args: string[], env: Record<string, string>) {
  // Isolate the command from the machine's Git configuration and repositories.
  const child: Record<string, string> = {
    ...env,
    LC_ALL: 'C',
    GIT_CONFIG_NOSYSTEM: '1',
    GIT_CONFIG_GLOBAL: process.platform === 'win32' ? 'NUL' : '/dev/null',
  }
  Reflect.deleteProperty(child, 'GIT_DIR')
  Reflect.deleteProperty(child, 'GIT_WORK_TREE')
  Reflect.deleteProperty(child, 'GIT_CONFIG_PARAMETERS')
  return spawnSync('git', args, { cwd: tmpdir(), env: child, encoding: 'utf8' })
}

describe('scrubbedParentEnv Git indexed configuration', () => {
  const removed: [string, Record<string, string>][] = [
    ['a single entry', {
      GIT_CONFIG_COUNT: '1',
      GIT_CONFIG_KEY_0: 'http.extraHeader',
      GIT_CONFIG_VALUE_0: 'Authorization: fixture',
    }],
    ['multiple entries', {
      GIT_CONFIG_COUNT: '2',
      GIT_CONFIG_KEY_0: 'safe.directory',
      GIT_CONFIG_VALUE_0: '*',
      GIT_CONFIG_KEY_1: 'user.name',
      GIT_CONFIG_VALUE_1: 'Fixture',
      GIT_CONFIG_KEY_10: 'core.bare',
      GIT_CONFIG_VALUE_10: 'false',
    }],
    ['mixed-case names', {
      Git_Config_Count: '2',
      git_config_key_0: 'http.extraHeader',
      gIt_CoNfIg_VaLuE_0: 'Authorization: fixture',
      GIT_config_KEY_1: 'user.name',
      git_CONFIG_value_1: 'Fixture',
    }],
    ['only a nonzero count', { GIT_CONFIG_COUNT: '1' }],
    ['only a zero count', { GIT_CONFIG_COUNT: '0' }],
    ['only a lowercase count', { git_config_count: '3' }],
    ['only a key', { GIT_CONFIG_KEY_0: 'user.name' }],
    ['only an orphan value', { GIT_CONFIG_VALUE_0: 'Authorization: fixture' }],
  ]

  it.each(removed)('removes the whole group for %s without changing the parent environment', (_name, group) => {
    Object.assign(process.env, group)
    const ordinary = {
      GIT_AUTHOR_NAME: 'Fixture Author',
      GIT_DIR: '/fixture/repository/.git',
      GIT_CONFIG_GLOBAL: '/fixture/global.gitconfig',
      GIT_CONFIG_NOSYSTEM: '1',
      GIT_TERMINAL_PROMPT: '0',
    }
    Object.assign(process.env, ordinary)

    expect(gitEnv(scrubbedParentEnv())).toEqual(ordinary)
    expect(gitEnv(process.env)).toEqual({ ...group, ...ordinary })
  })

  it('keeps ordinary Git variables and the independent legacy command-line configuration', () => {
    const ordinary = {
      GIT_AUTHOR_NAME: 'Fixture Author',
      GIT_AUTHOR_EMAIL: 'author@example.invalid',
      GIT_DIR: '/fixture/repository/.git',
      GIT_WORK_TREE: '/fixture/repository',
      GIT_CONFIG: '/fixture/config',
      GIT_CONFIG_SYSTEM: '/fixture/system.gitconfig',
      GIT_CONFIG_PARAMETERS: "'core.quotepath=false'",
      GIT_CONFIG_COUNTER: 'unrelated',
      git_pager: 'cat',
    }
    Object.assign(process.env, ordinary)

    expect(gitEnv(scrubbedParentEnv())).toEqual(ordinary)
  })

  it('lets Git read its configuration and honors an explicit replacement group', () => {
    Object.assign(process.env, {
      GIT_CONFIG_COUNT: '1',
      GIT_CONFIG_KEY_0: 'dsh.ambient',
      GIT_CONFIG_VALUE_0: 'inherited',
    })
    const scrubbed = scrubbedParentEnv()

    const config = runGit(['config', '--list'], scrubbed)
    expect(config.error).toBeUndefined()
    expect(config.stderr).toBe('')
    expect(config.status).toBe(0)
    expect(config.stdout).not.toContain('dsh.ambient')

    const explicit = runGit(['config', '--get', 'dsh.explicit'], {
      ...scrubbed,
      GIT_CONFIG_COUNT: '1',
      GIT_CONFIG_KEY_0: 'dsh.explicit',
      GIT_CONFIG_VALUE_0: 'forwarded',
    })
    expect(explicit.error).toBeUndefined()
    expect(explicit.stderr).toBe('')
    expect(explicit.status).toBe(0)
    expect(explicit.stdout.trim()).toBe('forwarded')
  })
})
