/** Best-effort V8 compile cache activation respects environment controls and never throws. */

import * as nodeModule from 'node:module'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { enableCliCompileCache } from '../src/compile-cache.ts'

vi.mock('node:module', () => ({
  enableCompileCache: vi.fn(),
}))

afterEach(() => {
  vi.clearAllMocks()
})

describe('enableCliCompileCache', () => {
  it('skips activation when NODE_DISABLE_COMPILE_CACHE is set', () => {
    enableCliCompileCache({ NODE_DISABLE_COMPILE_CACHE: '1' })
    expect(nodeModule.enableCompileCache).not.toHaveBeenCalled()
  })

  it('forwards NODE_COMPILE_CACHE or undefined when unset', () => {
    enableCliCompileCache({})
    expect(nodeModule.enableCompileCache).toHaveBeenNthCalledWith(1, undefined)

    enableCliCompileCache({ NODE_COMPILE_CACHE: '/tmp/custom-cache' })
    expect(nodeModule.enableCompileCache).toHaveBeenNthCalledWith(2, '/tmp/custom-cache')
  })

  it('ignores read-only or unavailable cache directory failures', () => {
    vi.mocked(nodeModule.enableCompileCache).mockImplementationOnce(() => {
      throw new Error('EACCES: read-only directory')
    })
    expect(() => { enableCliCompileCache({ NODE_COMPILE_CACHE: '/readonly' }) }).not.toThrow()
  })
})
