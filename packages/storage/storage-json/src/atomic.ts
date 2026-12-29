/**
 * Atomic whole-file replacement for the JSON backend.
 *
 * Publish protocol: write a same-directory temp file, fsync it, then
 * `rename()` over the target. Rename is an atomic replace on POSIX and on
 * Windows (libuv maps it to `MoveFileExW(..., MOVEFILE_REPLACE_EXISTING)`),
 * and replacement is the intended semantic here — unlike the session-log
 * backend's link()+unlink() no-clobber protocol, a unit file has exactly one
 * writer per process and last-write-wins is correct. After the rename the
 * parent directory is fsynced on POSIX so the new entry is crash-durable.
 * @module @deepseek-ai/dsh-storage-json/src/atomic
 */

import type { BigIntStats } from 'node:fs'
import { lstat, open, rename, rm } from 'node:fs/promises'
import { platform } from 'node:os'
import { dirname, join } from 'node:path'
import { randomUUID } from 'node:crypto'

/** Reuse only a private, single-link document with the exact serialized version and value. */
async function syncMatchingDocument(path: string, data: Buffer): Promise<boolean> {
  try {
    const entry = await lstat(path, { bigint: true })
    if (!entry.isFile() || entry.nlink !== 1n || entry.size !== BigInt(data.length)) return false
    if (platform() !== 'win32' && (entry.mode & 0o7777n) !== 0o600n) return false
    const sameVersion = (info: BigIntStats) => info.dev === entry.dev && info.ino === entry.ino
      && info.size === entry.size && info.mtimeNs === entry.mtimeNs && info.ctimeNs === entry.ctimeNs
    const file = await open(path, 'r+')
    try {
      if (!sameVersion(await file.stat({ bigint: true }))) return false
      const buffer = Buffer.allocUnsafe(Math.min(data.length, 64 * 1024))
      let offset = 0
      while (offset < data.length) {
        const { bytesRead } = await file.read(buffer, 0, Math.min(buffer.length, data.length - offset), offset)
        if (bytesRead === 0 || !buffer.subarray(0, bytesRead).equals(data.subarray(offset, offset + bytesRead))) return false
        offset += bytesRead
      }
      if (!sameVersion(await lstat(path, { bigint: true }))) return false
      await file.sync()
      return true
    } finally {
      await file.close()
    }
  } catch (error) {
    // A missing or unreadable document can still be replaced atomically.
    if (error instanceof Error && 'code' in error
      && (error.code === 'ENOENT' || error.code === 'EACCES' || error.code === 'EPERM')) return false
    throw error
  }
}

/**
 * Sync an exact match in place or durably replace `path` with `data`.
 * @param path - Absolute target file path.
 * @param data - Full new file content.
 * @returns resolution after the replacement is crash-durable.
 */
export async function writeAtomic(path: string, data: string): Promise<void> {
  const bytes = Buffer.from(data)
  if (await syncMatchingDocument(path, bytes)) {
    await fsyncDirectory(dirname(path))
    return
  }
  const tmp = join(dirname(path), `.${randomUUID()}.tmp`)
  try {
    const handle = await open(tmp, 'wx', 0o600)
    try {
      await handle.writeFile(bytes)
      await handle.sync()
    } finally {
      await handle.close()
    }
    await rename(tmp, path)
    await fsyncDirectory(dirname(path))
  } catch (error) {
    await rm(tmp, { force: true })
    throw error
  }
}

/**
 * Persist directory-entry changes on POSIX; skip this unsupported operation on Windows.
 * @param path - Absolute directory path.
 * @returns resolution after the directory is synced, or immediately on Windows.
 */
/* v8 ignore start -- Windows rejects O_RDONLY directory opens; POSIX coverage exercises this. */
export async function fsyncDirectory(path: string): Promise<void> {
  if (process.platform === 'win32') return
  const handle = await open(path, 'r')
  try {
    await handle.sync()
  } finally {
    await handle.close()
  }
}
/* v8 ignore stop */
