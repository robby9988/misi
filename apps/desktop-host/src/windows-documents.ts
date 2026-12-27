/** First-use Windows Documents lookup without verifying or creating the redirected folder. */

import { promisify } from 'node:util'
import type { Context } from '@deepseek-ai/cordis'
import type {} from '@deepseek-ai/dsh-workspace'
import type { KoffiFunc, LibraryHandle } from 'koffi'

// FDD39AD0-238F-46AF-ADB4-6C85480369C7, with the first three GUID fields in Windows byte order.
const FOLDERID_DOCUMENTS = Buffer.from('d09ad3fd8f23af46adb46c85480369c7', 'hex')
const KF_FLAG_DONT_VERIFY = 0x4000

type GetKnownFolderPath = KoffiFunc<(id: Buffer, flags: number, token: null, path: [bigint | null]) => number>

async function readDocuments(signal: AbortSignal): Promise<string | undefined> {
  const { default: koffi } = await import('koffi')
  signal.throwIfAborted()
  const ole = koffi.load('ole32.dll')
  let shell: LibraryHandle | undefined
  try {
    const free = ole.func('void __stdcall CoTaskMemFree(void *pointer)')
    shell = koffi.load('shell32.dll')
    const query = shell.func('int32_t __stdcall SHGetKnownFolderPath(const void *, uint32_t, void *, _Out_ void **)') as GetKnownFolderPath
    const path: [bigint | null] = [null]
    try {
      const status = await promisify(query.async)(FOLDERID_DOCUMENTS, KF_FLAG_DONT_VERIFY, null, path)
      const [pointer] = path
      if (status !== 0 || pointer === null || signal.aborted) return undefined
      return koffi.decode.string16(pointer)
    } finally {
      // Windows transfers the allocation even when the HRESULT indicates failure.
      if (path[0] !== null) free(path[0])
    }
  } finally {
    shell?.unload()
    ole.unload()
  }
}

/**
 * Provide lazy Windows Documents resolution. Cancellation stops the wait while
 * Host disposal drains any outstanding native calls through CoTaskMemFree.
 * @param ctx - Desktop Host lifetime.
 */
export function installWindowsDocuments(ctx: Context): void {
  const pending = new Set<Promise<string | undefined>>()
  ctx.effect(() => async () => { await Promise.allSettled(pending) })
  ctx.provide('windowsDocumentsDirectory', async (signal: AbortSignal) => {
    signal.throwIfAborted()
    const lookup = readDocuments(signal)
    pending.add(lookup)
    const finished = (): void => { pending.delete(lookup) }
    void lookup.then(finished, finished)
    const cancelled = Promise.withResolvers<never>()
    const abort = (): void => { cancelled.reject(signal.reason) }
    signal.addEventListener('abort', abort, { once: true })
    try {
      return await Promise.race([lookup, cancelled.promise])
    } finally {
      signal.removeEventListener('abort', abort)
    }
  })
}
