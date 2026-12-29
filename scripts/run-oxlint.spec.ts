import { describe, expect, it } from 'vitest'
import { createOxlintBatches, resolveOxlintBatching, resolveOxlintInvocation, splitOxlintArguments } from './run-oxlint.ts'

describe('Oxlint invocation', () => {
  it('keeps Oxlint\'s own worker default in CI', () => {
    expect(resolveOxlintInvocation(['.'], { CI: 'true', PATH: '/bin' }, 256)).toEqual({
      args: ['.', '--format=default'],
      env: { CI: 'true', PATH: '/bin' },
    })
  })

  it('bounds local invocations by the local worker budget', () => {
    expect(resolveOxlintInvocation(['.'], { PATH: '/bin' }, 256)).toEqual({
      args: ['.', '--threads=12'],
      env: { PATH: '/bin', GOMAXPROCS: '12' },
    })
    expect(resolveOxlintInvocation(['.'], {}, 4).args).toEqual(['.', '--threads=4'])
  })

  it('passes a caller\'s own worker bound through without the environment setting', () => {
    expect(resolveOxlintInvocation(['.', '--threads=2'], { PATH: '/bin' }, 256)).toEqual({
      args: ['.', '--threads=2'],
      env: { PATH: '/bin' },
    })
  })

  it('bounds both worker pools from one setting', () => {
    expect(resolveOxlintInvocation(['.', '--fix'], { DSH_OXLINT_THREADS: '4', GOMAXPROCS: '12' })).toEqual({
      args: ['.', '--fix', '--threads=4'],
      env: { DSH_OXLINT_THREADS: '4', GOMAXPROCS: '4' },
    })
  })

  it('uses location-preserving diagnostics in CI', () => {
    expect(resolveOxlintInvocation(['.'], { CI: 'true', DSH_OXLINT_THREADS: '4' })).toEqual({
      args: ['.', '--format=default', '--threads=4'],
      env: { CI: 'true', DSH_OXLINT_THREADS: '4', GOMAXPROCS: '4' },
    })
  })

  it('preserves an explicitly selected CI formatter', () => {
    expect(resolveOxlintInvocation(['.', '--format', 'github'], { CI: 'true' }).args)
      .toEqual(['.', '--format', 'github'])
  })

  it.each(['0', '-1', '1.5', 'auto'])('rejects invalid worker bound %s', (value) => {
    expect(() => resolveOxlintInvocation(['.'], { DSH_OXLINT_THREADS: value }))
      .toThrow('DSH_OXLINT_THREADS must be a positive integer')
  })

  it('rejects a competing direct worker bound', () => {
    expect(() => resolveOxlintInvocation(['.', '--threads=2'], { DSH_OXLINT_THREADS: '4' }))
      .toThrow('use DSH_OXLINT_THREADS instead')
  })
})

describe('batched Oxlint', () => {
  const gib = 1024 ** 3

  it('separates option values from lint paths', () => {
    expect(splitOxlintArguments(['--config', '.oxlintrc.json', '-D', 'correctness', '.', '--fix', '--', '-file.ts']))
      .toEqual({
        options: ['--config', '.oxlintrc.json', '-D', 'correctness', '--fix'],
        paths: ['.', '-file.ts'],
        unknown: false,
      })
  })

  it('enables local low-memory protection only for whole-repository type-aware linting', () => {
    expect(resolveOxlintBatching(['.'], {}, 16 * gib)).toEqual({ batched: true, automatic: true })
    expect(resolveOxlintBatching(['.', '--fix'], {}, 16 * gib).batched).toBe(true)
    expect(resolveOxlintBatching(['.'], {}, 32 * gib).batched).toBe(false)
    expect(resolveOxlintBatching(['.'], { CI: 'true' }, 16 * gib).batched).toBe(false)
    expect(resolveOxlintBatching(['.'], { DSH_OXLINT_BATCHED: '0' }, 16 * gib).batched).toBe(false)
    expect(resolveOxlintBatching(
      ['--config', '.oxlintrc.staged.json', '--fix', '--no-error-on-unmatched-pattern', 'scripts/a.ts'],
      {}, 16 * gib,
    ).batched).toBe(false)
    expect(resolveOxlintBatching(['--config', '.oxlintrc.staged.json', '.'], {}, 16 * gib).batched).toBe(false)
    expect(resolveOxlintBatching(['.', '--format', 'sarif'], {}, 16 * gib).batched).toBe(false)
  })

  it('supports explicit batching and rejects invalid environment settings', () => {
    expect(resolveOxlintBatching(['.', '--batched'], { CI: 'true' }, 64 * gib))
      .toEqual({ batched: true, automatic: false })
    expect(resolveOxlintBatching(['scripts'], { DSH_OXLINT_BATCHED: '1' }, 64 * gib).batched).toBe(true)
    expect(() => resolveOxlintBatching(['.'], { DSH_OXLINT_BATCHED: 'yes' }))
      .toThrow('DSH_OXLINT_BATCHED must be 0 or 1')
  })

  it('covers each file once while preserving package groups and TypeScript domains', () => {
    const files = [
      'packages/a/one/src/a.ts',
      'packages/a/one/src/b.ts',
      'packages/a/two/src/a.ts',
      'packages/a/two/src/b.ts',
      'packages/client/ui/src/a.ts',
      'scripts/client.client.spec.ts',
      'root.ts',
    ]
    const batches = createOxlintBatches([...files, 'root.ts'], 3)
    expect(batches.flat().sort()).toEqual([...files].sort())
    expect(batches.every(batch => batch.length <= 3)).toBe(true)
    expect(batches.find(batch => batch.includes('packages/a/one/src/a.ts'))).toContain('packages/a/one/src/b.ts')
    const client = new Set(['packages/client/ui/src/a.ts', 'scripts/client.client.spec.ts'])
    for (const batch of batches) {
      expect(batch.every(file => client.has(file)) || batch.every(file => !client.has(file))).toBe(true)
    }
  })
})
