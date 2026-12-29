import fc from 'fast-check'
import { describe, expect, it } from 'vitest'
import {
  abbreviateHomePath, fileAddressFor, isAbsoluteWorkspacePath, parseFileAddress, pathPartsOf, relativizeToCwd,
  resolveWorkspacePath, workspaceTitleOf,
} from '@deepseek-ai/dsh-util-workspace-path'

describe('Workspace path helpers', () => {
  it('addresses a file by its absolute path when the path or the Session directory supplies one', () => {
    expect(fileAddressFor('s', '/w', 'src/a.ts')).toBe('dsh-resource://file/session/s//w/src/a.ts')
    expect(fileAddressFor('s', '/w/', './src/a.ts')).toBe('dsh-resource://file/session/s//w/src/a.ts')
    expect(fileAddressFor('s', '/w/', '/w/src/a.ts')).toBe('dsh-resource://file/session/s//w/src/a.ts')
    expect(fileAddressFor('s', '/w', '/w')).toBe('dsh-resource://file/session/s//w')
    expect(fileAddressFor('s', '/w', '/work/a.ts')).toBe('dsh-resource://file/session/s//work/a.ts')
    expect(fileAddressFor('s', undefined, '/etc/hosts')).toBe('dsh-resource://file/session/s//etc/hosts')
    expect(fileAddressFor('s', 'C:\\w', 'x.ts')).toBe('dsh-resource://file/session/s/C:/w/x.ts')
    expect(fileAddressFor('s', 'C:\\w', 'C:\\w\\x.ts')).toBe('dsh-resource://file/session/s/C:/w/x.ts')
    expect(fileAddressFor('s', 'C:\\w', 'D:\\x.ts')).toBe('dsh-resource://file/session/s/D:/x.ts')
    expect(fileAddressFor('s', '\\\\server\\share', 'x.ts')).toBe('dsh-resource://file/session/s///server/share/x.ts')
    expect(fileAddressFor('s', '\\\\server\\share', '\\\\server\\share\\x.ts')).toBe('dsh-resource://file/session/s///server/share/x.ts')
    expect(fileAddressFor('s', undefined, '\\\\server\\share\\x.ts')).toBe('dsh-resource://file/session/s///server/share/x.ts')
  })

  it('keeps a relative path relative while the Session directory is unknown', () => {
    expect(fileAddressFor('s', undefined, 'src/a.ts')).toBe('dsh-resource://file/session/s/src/a.ts')
    expect(fileAddressFor('s', '', './src/a.ts')).toBe('dsh-resource://file/session/s/src/a.ts')
  })

  it('keeps parent segments in the address for the Host to resolve', () => {
    const joined = fileAddressFor('s', '/workspace', '../outside/a.txt')
    expect(joined).toBe('dsh-resource://file/session/s//workspace/../outside/a.txt')
    expect(parseFileAddress(joined)).toEqual({ scope: 'session', sessionId: 's', path: '/workspace/../outside/a.txt' })
    const relative = fileAddressFor('s', undefined, '../outside/a.txt')
    expect(relative).toBe('dsh-resource://file/session/s/../outside/a.txt')
    expect(parseFileAddress(relative)).toEqual({ scope: 'session', sessionId: 's', path: '../outside/a.txt' })
  })

  it('classifies POSIX, Windows drive, and UNC paths as absolute and everything else as relative', () => {
    expect(isAbsoluteWorkspacePath('/a/b')).toBe(true)
    expect(isAbsoluteWorkspacePath('C:\\x\\a.ts')).toBe(true)
    expect(isAbsoluteWorkspacePath('C:/x/a.ts')).toBe(true)
    expect(isAbsoluteWorkspacePath('\\\\server\\share')).toBe(true)
    expect(isAbsoluteWorkspacePath('src/a.ts')).toBe(false)
    expect(isAbsoluteWorkspacePath('')).toBe(false)
  })

  it('resolves relative paths without changing absolute paths', () => {
    expect(resolveWorkspacePath('/w', 'src/a.ts')).toBe('/w/src/a.ts')
    expect(resolveWorkspacePath('/w', '././src/a.ts')).toBe('/w/src/a.ts')
    expect(resolveWorkspacePath('C:\\w', '.\\src\\a.ts')).toBe('C:\\w\\src\\a.ts')
    expect(resolveWorkspacePath('/w', '../a.ts')).toBe('/w/../a.ts')
    expect(resolveWorkspacePath('/w/', '/abs/a.ts')).toBe('/abs/a.ts')
    expect(resolveWorkspacePath(undefined, 'src/a.ts')).toBe('src/a.ts')
    expect(resolveWorkspacePath('', 'src/a.ts')).toBe('src/a.ts')
    expect(resolveWorkspacePath('/w', 'C:\\x\\a.ts')).toBe('C:\\x\\a.ts')
    expect(resolveWorkspacePath('/w', '\\\\server\\share')).toBe('\\\\server\\share')
  })

  it('preserves the drive separator and the same file identity for absolute and relative links', () => {
    const drive = fc.integer({ min: 65, max: 90 }).map(code => String.fromCharCode(code) + ':')
    const names = fc.array(fc.constantFrom('src', '雪', 'a b', 'test#1', '100%'), { maxLength: 5 })
    fc.assert(fc.property(drive, fc.constantFrom('/', '\\'), names, fc.nat(6), (letter, sep, dirs, dots) => {
      const cwd = [letter, ...dirs, ''].join(sep)
      const relative = ['src', 'a.ts'].join(sep)
      const link = ('.' + sep).repeat(dots) + relative
      const absolute = cwd + relative
      expect(resolveWorkspacePath(cwd, link)).toBe(absolute)
      expect(relativizeToCwd(absolute, cwd)).toBe(relative)
      const address = fileAddressFor('s', cwd, link)
      expect(address).toBe(fileAddressFor('s', cwd, absolute))
      expect(parseFileAddress(address)).toEqual({ scope: 'session', sessionId: 's', path: absolute.replaceAll('\\', '/') })
    }), { examples: [['C:', '\\', [], 0], ['C:', '\\', ['work'], 0], ['C:', '/', ['work'], 2]] })
  })

  it('preserves parent segments and encoded path characters when the workspace moves', () => {
    const name = fc.array(fc.constantFrom('a', '#', '?', '%', ' ', '雪', '😀'), { minLength: 1 }).map(items => items.join(''))
    fc.assert(fc.property(name, fc.integer({ min: 1, max: 5 }), (filename, count) => {
      const path = '../'.repeat(count) + filename
      const address = fileAddressFor('s', '/work', path)
      expect(parseFileAddress(address + '?preview#anchor')).toEqual({
        scope: 'session', sessionId: 's', path: '/work/' + path,
      })
      expect(fileAddressFor('s', '/moved', '/work/' + path)).toBe(address)
      expect(relativizeToCwd('/work-other/' + path, '/work')).toBe('/work-other/' + path)
    }), { examples: [['a#b?c', 1]] })
  })

  it('abbreviates only descendants of a POSIX home', () => {
    expect(abbreviateHomePath('/Users/u', '/Users/u')).toBe('~')
    expect(abbreviateHomePath('/Users/u/', '/Users/u')).toBe('~')
    expect(abbreviateHomePath('/Users/u/Documents/project', '/Users/u')).toBe('~/Documents/project')
    expect(abbreviateHomePath('/Users/u2/a.ts', '/Users/u')).toBe('/Users/u2/a.ts')
    expect(abbreviateHomePath('/Users/u/a.ts')).toBe('/Users/u/a.ts')
    expect(abbreviateHomePath('/Users/u/a.ts', '')).toBe('/Users/u/a.ts')
    expect(abbreviateHomePath('/etc/hosts', '/')).toBe('/etc/hosts')
    expect(abbreviateHomePath('C:\\Users\\u\\project', 'C:\\Users\\u')).toBe('C:\\Users\\u\\project')
    expect(abbreviateHomePath('\\\\server\\share\\u', '\\\\server\\share\\u'))
      .toBe('\\\\server\\share\\u')
  })

  it('reads the final path segment on both path styles', () => {
    expect(workspaceTitleOf('/work/project/')).toBe('project')
    expect(workspaceTitleOf('C:\\work\\project\\')).toBe('project')
    expect(workspaceTitleOf('/')).toBe('')
  })

  it('splits a path for display after the last separator of either kind, keeping the separator with the directories', () => {
    expect(pathPartsOf('/work/project/notes.md')).toEqual({ directory: '/work/project/', name: 'notes.md' })
    expect(pathPartsOf('C:\\work\\project\\notes.md')).toEqual({ directory: 'C:\\work\\project\\', name: 'notes.md' })
    expect(pathPartsOf('\\\\host\\share/notes.md')).toEqual({ directory: '\\\\host\\share/', name: 'notes.md' })
    expect(pathPartsOf('/work/project/')).toEqual({ directory: '/work/', name: 'project' })
  })

  it('makes a separator-less or separator-only path all name', () => {
    expect(pathPartsOf('notes.md')).toEqual({ directory: '', name: 'notes.md' })
    expect(pathPartsOf('/')).toEqual({ directory: '', name: '/' })
  })

  it.each([
    ['/work/report.txt', '/work', 'report.txt'],
    ['/work/reports/result.pdf', '/work/', 'reports/result.pdf'],
    ['/work-other/report.txt', '/work', '/work-other/report.txt'],
    ['/other/report.txt', '/work', '/other/report.txt'],
    ['report.txt', '/work', 'report.txt'],
    ['/work/report.txt', undefined, '/work/report.txt'],
    ['/work/report.txt', '', '/work/report.txt'],
    ['/report.txt', '/', 'report.txt'],
    [String.raw`C:\work\reports\result.pdf`, String.raw`C:\work`, String.raw`reports\result.pdf`],
    [String.raw`\\server\share\report.txt`, String.raw`\\server\share`, 'report.txt'],
  ])('displays %s relative to %s only within that workspace', (path, cwd, label) => {
    expect(relativizeToCwd(path, cwd)).toBe(label)
  })
})
