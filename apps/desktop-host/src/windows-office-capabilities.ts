/** Fast Windows Office COM CLSID capability probe using advapi32.dll via koffi. */

import type { Context } from '@deepseek-ai/cordis'
import type {} from '@deepseek-ai/dsh-windows-desktop'

const HKEY_CLASSES_ROOT = 0x80000000n
const KEY_READ = 0x20019
const KEY_WOW64_64KEY = 0x0100
const KEY_WOW64_32KEY = 0x0200
const REG_SZ = 1
const REG_EXPAND_SZ = 2
const GUID_PATTERN = /^\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?$/u

/** Resolved local Office COM installation flags. */
export interface WindowsOfficeCapabilities {
  readonly excel: boolean
  readonly word: boolean
  readonly outlook: boolean
}

/**
 * Query HKEY_CLASSES_ROOT\<ProgId>\CLSID in 64-bit and 32-bit registry views without spawning PowerShell.
 * Mirrors Get-OfficeClsid in `@deepseek-ai/dsh-windows-desktop`.
 * @param signal - caller cancellation signal.
 * @returns installation flags, or undefined if koffi/advapi32 cannot be queried.
 */
export async function readWindowsOfficeCapabilities(
  signal: AbortSignal,
): Promise<WindowsOfficeCapabilities | undefined> {
  signal.throwIfAborted()
  const { default: koffi } = await import('koffi')
  signal.throwIfAborted()
  const advapi = koffi.load('advapi32.dll')
  try {
    const openKey = advapi.func(
      'int32_t __stdcall RegOpenKeyExW(uintptr_t hKey, const char16_t *lpSubKey, uint32_t ulOptions, uint32_t samDesired, _Out_ uintptr_t *phkResult)',
    )
    const queryValue = advapi.func(
      'int32_t __stdcall RegQueryValueExW(uintptr_t hKey, const char16_t *lpValueName, void *lpReserved, _Out_ uint32_t *lpType, void *lpData, _Inout_ uint32_t *lpcbData)',
    )
    const closeKey = advapi.func('int32_t __stdcall RegCloseKey(uintptr_t hKey)')

    const hasClsid = (progId: string): boolean => {
      for (const view of [KEY_WOW64_64KEY, KEY_WOW64_32KEY]) {
        const handle: [bigint] = [0n]
        const status = openKey(HKEY_CLASSES_ROOT, `${progId}\\CLSID`, 0, KEY_READ | view, handle) as number
        if (status !== 0) continue
        try {
          const valueType: [number] = [0]
          const buffer = Buffer.alloc(256)
          const byteSize: [number] = [buffer.length]
          const queryStatus = queryValue(handle[0], null, null, valueType, buffer, byteSize) as number
          if (queryStatus === 0 && (valueType[0] === REG_SZ || valueType[0] === REG_EXPAND_SZ) && byteSize[0] >= 2) {
            const text = buffer.subarray(0, byteSize[0]).toString('utf16le').replace(/\0+$/u, '').trim()
            if (GUID_PATTERN.test(text)) return true
          }
        } finally {
          closeKey(handle[0])
        }
      }
      return false
    }

    return {
      excel: hasClsid('Excel.Application'),
      word: hasClsid('Word.Application'),
      outlook: hasClsid('Outlook.Application'),
    }
  } finally {
    advapi.unload()
  }
}

/**
 * Provide lazy, memoized-for-lifetime Office COM capability reads on Desktop Host before presets mount.
 * @param ctx - Desktop Host root context.
 */
export function installWindowsOfficeCapabilities(ctx: Context): void {
  let cached: Promise<WindowsOfficeCapabilities | undefined> | undefined
  ctx.effect(() => () => { cached = undefined }, 'desktop-host: windows office capabilities')
  ctx.provide('windowsOfficeCapabilities', async (signal: AbortSignal) => {
    signal.throwIfAborted()
    if (cached === undefined) {
      const attempt = readWindowsOfficeCapabilities(signal).catch(() => undefined)
      cached = attempt
      void attempt.then((value) => {
        if (value === undefined && cached === attempt) cached = undefined
      })
    }
    const cancelled = Promise.withResolvers<never>()
    const onAbort = (): void => { cancelled.reject(signal.reason) }
    signal.addEventListener('abort', onAbort, { once: true })
    try {
      return await Promise.race([cached, cancelled.promise])
    } finally {
      signal.removeEventListener('abort', onAbort)
    }
  })
}
