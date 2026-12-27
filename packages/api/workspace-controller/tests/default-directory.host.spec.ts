import { describe, expect, it, vi } from 'vitest'
import type { NativeCommandRunner } from '@deepseek-ai/dsh-native-command'
import { defaultWorkspaceDirectory, validateDocumentsDirectory } from '../src/default-directory.ts'

describe('system Documents directory', () => {
  it.each([
    ['darwin', '/Users/a/文档/\n', '/Users/a/文档/deepseek-harness/default-workspace', 'osascript'],
    ['win32', 'D:\\Redirected Documents\r\n', 'D:\\Redirected Documents\\deepseek-harness\\default-workspace', 'powershell.exe'],
    ['linux', '/home/a/My Documents\n', '/home/a/My Documents/deepseek-harness/default-workspace', 'xdg-user-dir'],
  ] as const)('uses the %s account directory and preserves spaces and Unicode', async (platform, stdout, path, command) => {
    const run = vi.fn<NativeCommandRunner>(async () => ({ stdout, stderr: '' }))
    const signal = new AbortController().signal
    await expect(defaultWorkspaceDirectory(undefined, signal, { platform, run })).resolves.toBe(path)
    expect(run).toHaveBeenCalledWith(command, expect.any(Array), signal, 'hidden')
  })

  it('uses the configured directory without a system lookup', async () => {
    const run = vi.fn<NativeCommandRunner>()
    await expect(defaultWorkspaceDirectory('/documents', new AbortController().signal, { platform: 'linux', run }))
      .resolves.toBe('/documents/deepseek-harness/default-workspace')
    expect(run).not.toHaveBeenCalled()
  })

  it('preserves redirected Windows Documents and gives the configured path precedence', async () => {
    const windowsDocuments = vi.fn(async () => '\\\\server\\share\\我的 文档')
    const run = vi.fn<NativeCommandRunner>()
    const signal = new AbortController().signal
    const options = { platform: 'win32', windowsDocuments, run } as const
    await expect(defaultWorkspaceDirectory('D:\\Explicit', signal, options))
      .resolves.toBe('D:\\Explicit\\deepseek-harness\\default-workspace')
    expect(windowsDocuments).not.toHaveBeenCalled()
    await expect(defaultWorkspaceDirectory(undefined, signal, options))
      .resolves.toBe('\\\\server\\share\\我的 文档\\deepseek-harness\\default-workspace')
    expect(windowsDocuments).toHaveBeenCalledWith(signal)
    expect(run).not.toHaveBeenCalled()
  })

  it.each(['', undefined, 'relative', new Error('lookup failed')])('keeps the lookup budget after a Windows result of %s', async (result) => {
    const windowsDocuments = async () => {
      if (result instanceof Error) throw result
      return result
    }
    const run = vi.fn<NativeCommandRunner>(async () => ({ stdout: 'D:\\Redirected\r\n', stderr: '' }))
    const signal = new AbortController().signal
    await expect(defaultWorkspaceDirectory(undefined, signal, { platform: 'win32', windowsDocuments, run }))
      .resolves.toBe('D:\\Redirected\\deepseek-harness\\default-workspace')
    expect(run).toHaveBeenCalledExactlyOnceWith('powershell.exe', expect.any(Array), signal, 'hidden')
  })

  it('reports an unavailable Windows directory if neither query supplies a path', async () => {
    const run: NativeCommandRunner = async () => ({ stdout: '\r\n', stderr: '' })
    const windowsDocuments = async () => undefined
    await expect(defaultWorkspaceDirectory(undefined, new AbortController().signal, { platform: 'win32', windowsDocuments, run }))
      .rejects.toThrow('system Documents directory is unavailable')
  })

  it('never starts the fallback after cancellation or a deadline during Windows lookup', async () => {
    const lifetime = new AbortController()
    const run = vi.fn<NativeCommandRunner>()
    const reason = new DOMException('lookup deadline', 'TimeoutError')
    const windowsDocuments = async () => {
      lifetime.abort(reason)
      return undefined
    }
    await expect(defaultWorkspaceDirectory(undefined, lifetime.signal, { platform: 'win32', windowsDocuments, run }))
      .rejects.toBe(reason)
    expect(run).not.toHaveBeenCalled()
  })

  it.each(['', '\r\n', '/home/a\n'])('rejects an unavailable XDG directory %j', async (stdout) => {
    const run: NativeCommandRunner = async () => ({ stdout, stderr: '' })
    await expect(defaultWorkspaceDirectory(undefined, new AbortController().signal, { platform: 'linux', home: '/home/a', run }))
      .rejects.toThrow('unavailable')
  })

  it('propagates lookup failure and cancellation', async () => {
    const run: NativeCommandRunner = async () => { throw new Error('lookup denied') }
    await expect(defaultWorkspaceDirectory(undefined, new AbortController().signal, { platform: 'darwin', run }))
      .rejects.toThrow('lookup denied')
    await expect(defaultWorkspaceDirectory('/documents', AbortSignal.abort(), { platform: 'linux' }))
      .rejects.toThrow()
    await expect(defaultWorkspaceDirectory(undefined, new AbortController().signal, { platform: 'freebsd' }))
      .rejects.toThrow('unavailable')
  })

  it.each(['relative', 'C:relative', '\\rooted'])('rejects a Windows path without a fully qualified root: %s', (path) => {
    expect(() => validateDocumentsDirectory(path, 'win32')).toThrow('fully qualified')
  })

  it('accepts redirected UNC Documents directories', () => {
    expect(validateDocumentsDirectory('\\\\server\\share\\Documents', 'win32')).toBe('\\\\server\\share\\Documents')
    expect(() => validateDocumentsDirectory('relative', 'linux')).toThrow('fully qualified')
  })
})
