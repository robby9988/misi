/** Exercise Windows known-folder ownership without reading the account's Documents directory. */

import { Context } from '@deepseek-ai/cordis'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { installWindowsDocuments } from '../src/windows-documents.ts'

type Complete = (error: Error | null, status: number) => void
type Query = (id: Buffer, flags: number, token: null, path: [bigint | null], complete: Complete) => void

const native = vi.hoisted(() => ({
  query: vi.fn<Query>(),
  free: vi.fn<(pointer: bigint) => void>(),
  decode: vi.fn<(pointer: bigint) => string>(),
  unload: vi.fn<(dll: string) => void>(),
}))

vi.mock('koffi', () => ({
  default: {
    load: (dll: string) => ({
      func: (signature: string) => {
        if (dll === 'shell32.dll' && signature.includes('SHGetKnownFolderPath')) return { async: native.query }
        if (dll === 'ole32.dll' && signature.includes('CoTaskMemFree')) return native.free
        throw new Error('Unexpected native binding')
      },
      unload: () => { native.unload(dll) },
    }),
    decode: { string16: native.decode },
  },
}))

let ctx: Context

beforeEach(() => {
  vi.resetAllMocks()
  ctx = new Context()
  installWindowsDocuments(ctx)
})

afterEach(async () => { await ctx.fiber.dispose() })

describe('Windows Documents lookup', () => {
  it('requests the redirected Documents folder without verification or creation and releases the path', async () => {
    native.query.mockImplementation((id, flags, token, path, complete) => {
      expect(id.toString('hex')).toBe('d09ad3fd8f23af46adb46c85480369c7')
      expect(flags).toBe(0x4000)
      expect(token).toBeNull()
      path[0] = 42n
      complete(null, 0)
    })
    native.decode.mockReturnValue('\\\\server\\share\\文档')
    await expect(ctx.get('windowsDocumentsDirectory')!(new AbortController().signal)).resolves.toBe('\\\\server\\share\\文档')
    expect(native.decode).toHaveBeenCalledWith(42n)
    expect(native.free).toHaveBeenCalledExactlyOnceWith(42n)
    expect(native.unload.mock.calls.flat().sort()).toEqual(['ole32.dll', 'shell32.dll'])
    await ctx.fiber.dispose()
    expect(ctx.get('windowsDocumentsDirectory')).toBeUndefined()
  })

  it.each([null, 17n])('ignores failed output and frees any allocation (%s)', async (pointer) => {
    native.query.mockImplementation((_id, _flags, _token, path, complete) => {
      path[0] = pointer
      complete(null, -1)
    })
    await expect(ctx.get('windowsDocumentsDirectory')!(new AbortController().signal)).resolves.toBeUndefined()
    expect(native.decode).not.toHaveBeenCalled()
    expect(native.free.mock.calls).toEqual(pointer === null ? [] : [[pointer]])
    expect(native.unload).toHaveBeenCalledTimes(2)
  })

  it('frees the native path if decoding fails', async () => {
    native.query.mockImplementation((_id, _flags, _token, path, complete) => {
      path[0] = 19n
      complete(null, 0)
    })
    native.decode.mockImplementation(() => { throw new Error('decode failed') })
    await expect(ctx.get('windowsDocumentsDirectory')!(new AbortController().signal)).rejects.toThrow('decode failed')
    expect(native.free).toHaveBeenCalledExactlyOnceWith(19n)
    expect(native.unload).toHaveBeenCalledTimes(2)
  })

  it('unloads the bindings and releases an allocated output on callback failure', async () => {
    native.query.mockImplementation((_id, _flags, _token, path, complete) => {
      path[0] = 23n
      complete(new Error('bridge failed'), 0)
    })
    await expect(ctx.get('windowsDocumentsDirectory')!(new AbortController().signal)).rejects.toThrow('bridge failed')
    expect(native.decode).not.toHaveBeenCalled()
    expect(native.free).toHaveBeenCalledExactlyOnceWith(23n)
    expect(native.unload).toHaveBeenCalledTimes(2)
  })

  it('skips a cancelled request and drains late native completion before Host disposal', async () => {
    const query = ctx.get('windowsDocumentsDirectory')!
    await expect(query(AbortSignal.abort())).rejects.toThrow()
    expect(native.query).not.toHaveBeenCalled()
    const entered = Promise.withResolvers<() => void>()
    native.query.mockImplementation((_id, _flags, _token, path, complete) => {
      entered.resolve(() => {
        path[0] = 99n
        complete(null, 0)
      })
    })
    const lifetime = new AbortController()
    const lookup = query(lifetime.signal)
    const complete = await entered.promise
    const reason = new DOMException('directory deadline', 'TimeoutError')
    lifetime.abort(reason)
    try {
      await expect(lookup).rejects.toBe(reason)
      expect(native.unload).not.toHaveBeenCalled()
    } finally {
      const disposal = ctx.fiber.dispose()
      complete()
      await disposal
    }
    expect(native.decode).not.toHaveBeenCalled()
    expect(native.free).toHaveBeenCalledExactlyOnceWith(99n)
    expect(native.unload).toHaveBeenCalledTimes(2)
  })
})
