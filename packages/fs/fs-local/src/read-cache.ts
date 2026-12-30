/** Instance-owned, bounded immutable text retained between verified local reads. */

import type { FsTargetKey, FsVersion } from '@deepseek-ai/dsh-fs'

/** Validated retention limits for one filesystem provider. */
export interface ReadCacheLimits {
  /** Maximum retained text cost, charging two bytes per UTF-16 code unit. */
  maxBytes: number
  /** Maximum raw file size eligible for retention. */
  maxFileBytes: number
  /** Maximum entries, including empty files. */
  maxEntries: number
  /** Milliseconds an unaccessed entry is retained before eviction; `0` or omission disables idle expiry. */
  idleTtlMs?: number
}

interface Entry {
  version: FsVersion
  text: string
  bytes: number
  lastAccessedAt: number
}

/** Retains immutable text only; callers verify an opened file before every lookup. */
export class ReadTextCache {
  private readonly entries = new Map<FsTargetKey, Entry>()
  private readonly idleTtlMs: number
  private retainedBytes = 0
  private epoch: symbol | undefined = Symbol()
  private idleTimer: NodeJS.Timeout | undefined

  constructor(readonly limits: ReadCacheLimits) {
    this.idleTtlMs = limits.idleTtlMs ?? 0
  }

  /** Capture the admission generation before asynchronous I/O; disposal returns undefined. */
  get generation(): symbol | undefined { return this.epoch }

  /**
   * Find text verified against the current opened-file version and refresh its LRU position.
   * @param key - canonical local target identity.
   * @param version - fresh metadata from the opened file.
   * @returns retained text, or undefined when absent, expired, or changed.
   */
  get(key: FsTargetKey, version: FsVersion): string | undefined {
    const entry = this.entries.get(key)
    if (entry === undefined) return undefined
    const now = Date.now()
    this.remove(key)
    if (entry.version !== version) return undefined
    if (this.idleTtlMs > 0 && now - entry.lastAccessedAt >= this.idleTtlMs) return undefined
    entry.lastAccessedAt = now
    this.entries.set(key, entry)
    this.retainedBytes += entry.bytes
    this.scheduleIdleEviction(now)
    return entry.text
  }

  /**
   * Admit stable decoded text only if no mutation or disposal overlapped the read.
   * @param key - canonical local target identity.
   * @param version - unchanged pre/post-read metadata from one opened file.
   * @param text - validated immutable text; no caller-owned byte storage is retained.
   * @param generation - generation captured before the read.
   */
  put(key: FsTargetKey, version: FsVersion, text: string, generation: symbol | undefined): void {
    if (generation === undefined || generation !== this.epoch) return
    const bytes = text.length * 2
    if (bytes > this.limits.maxBytes) return
    const now = Date.now()
    this.pruneExpired(now)
    this.remove(key)
    for (const oldest of this.entries.keys()) {
      if (this.entries.size < this.limits.maxEntries && this.retainedBytes + bytes <= this.limits.maxBytes) break
      this.remove(oldest)
    }
    this.entries.set(key, { version, text, bytes, lastAccessedAt: now })
    this.retainedBytes += bytes
    this.scheduleIdleEviction(now)
  }

  /**
   * Evict mutation targets and prevent earlier reads from repopulating the cache.
   * @param keys - every target involved in the mutation, including both move paths.
   */
  invalidate(keys: readonly FsTargetKey[]): void {
    if (this.epoch !== undefined) this.epoch = Symbol()
    for (const key of keys) this.remove(key)
  }

  /** Release retained text and permanently disable admission from outstanding reads. */
  dispose(): void {
    this.epoch = undefined
    this.clearIdleTimer()
    this.entries.clear()
    this.retainedBytes = 0
  }

  private remove(key: FsTargetKey): void {
    const entry = this.entries.get(key)
    if (entry === undefined) return
    this.entries.delete(key)
    this.retainedBytes -= entry.bytes
    if (this.entries.size === 0) this.clearIdleTimer()
  }

  private pruneExpired(now: number): void {
    if (this.idleTtlMs === 0) return
    for (const [key, entry] of this.entries) {
      if (now - entry.lastAccessedAt < this.idleTtlMs) break
      this.remove(key)
    }
  }

  private scheduleIdleEviction(now: number): void {
    if (this.idleTtlMs === 0 || this.idleTimer !== undefined) return
    const oldest = this.entries.values().next().value
    if (oldest === undefined) return
    const delayMs = Math.max(1, oldest.lastAccessedAt + this.idleTtlMs - now)
    this.idleTimer = setTimeout(() => {
      this.idleTimer = undefined
      const firedAt = Date.now()
      this.pruneExpired(firedAt)
      this.scheduleIdleEviction(firedAt)
    }, delayMs)
    this.idleTimer.unref()
  }

  private clearIdleTimer(): void {
    if (this.idleTimer === undefined) return
    clearTimeout(this.idleTimer)
    this.idleTimer = undefined
  }
}
