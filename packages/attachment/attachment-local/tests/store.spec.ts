import { createHash } from 'node:crypto'
import { constants } from 'node:fs'
import { chmod, lstat, mkdir, readFile, readdir, stat, writeFile } from 'node:fs/promises'
import { platform, tmpdir } from 'node:os'
import { dirname, join, parse, resolve } from 'node:path'
import { mkdtemp, rm } from 'node:fs/promises'
import { afterEach, describe, expect, it, onTestFinished, vi } from 'vitest'
import sharp from 'sharp'
import type { ImageAttachmentLimits } from '@deepseek-ai/dsh-attachment'
import { LocalAttachmentStore } from '../src/index.ts'
import { Context } from '@deepseek-ai/cordis'
import { saveFileStreamVerbatim } from '../src/file-store.ts'
import type { NormalizationPolicy } from '../src/normalization.ts'
import {
  commitPreparedImageFile,
  prepareImageFile,
  publishImmutableObject,
  publishImmutableObjectStream,
  readImageFile,
  saveImageFile,
} from '../src/store.ts'

const fsControl = vi.hoisted(() => ({
  readSignals: [] as AbortSignal[],
  syncedDirectories: [] as string[],
  staged: 0,
}))

vi.mock('node:os', async (importOriginal) => {
  const actual = await importOriginal<typeof import('node:os')>()
  return { ...actual, platform: vi.fn(actual.platform) }
})

vi.mock('node:fs/promises', async (importOriginal) => {
  const actual = await importOriginal<typeof import('node:fs/promises')>()
  return {
    ...actual,
    chmod: vi.fn(actual.chmod),
    lstat: vi.fn(actual.lstat),
    readFile(...args: Parameters<typeof actual.readFile>): ReturnType<typeof actual.readFile> {
      const options = args[1]
      if (typeof options === 'object' && options !== null) {
        const signal = (options as { signal?: AbortSignal }).signal
        if (signal !== undefined) fsControl.readSignals.push(signal)
      }
      return actual.readFile(...args)
    },
    async open(...args: Parameters<typeof actual.open>): ReturnType<typeof actual.open> {
      if (args[1] === constants.O_RDONLY) fsControl.syncedDirectories.push(String(args[0]))
      if (typeof args[1] === 'number' && (args[1] & constants.O_CREAT) !== 0) fsControl.staged++
      return actual.open(...args)
    },
  }
})

const PNG = Uint8Array.from(Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAACXBIWXMAAAPoAAAD6AG1e1JrAAAADElEQVQImWNgZGIGAAAOAAeCcsnOAAAAAElFTkSuQmCC',
  'base64',
))

const POLICY: NormalizationPolicy = { maxPixels: 2048 * 2048, maxDimension: 8192, maxBytes: 1024 * 1024 }

const LIMITS: ImageAttachmentLimits = {
  maxImageBytes: 1024,
  maxImagesPerMessage: 2,
  maxMessageImageBytes: 2048,
  maxImagePixels: 16,
  maxImageDimension: 2000,
  mediaTypes: ['image/png', 'image/jpeg', 'image/webp', 'image/gif'],
}

const roots: string[] = []

async function root(): Promise<string> {
  const value = await mkdtemp(join(tmpdir(), 'dsh-attachment-'))
  roots.push(value)
  return join(value, 'attachments', 'v1')
}

function parentChainToRoot(path: string): string[] {
  const parents: string[] = []
  let level = resolve(path)
  const root = parse(level).root
  while (level !== root) {
    level = dirname(level)
    parents.push(level)
  }
  return parents
}

afterEach(async () => {
  await Promise.all(roots.splice(0).map(path => rm(path, { recursive: true, force: true })))
})

describe('file stream staging', () => {
  async function service() {
    const ctx = new Context()
    onTestFinished(() => ctx.fiber.dispose())
    await ctx.plugin(LocalAttachmentStore, { dshHome: dirname(dirname(await root())) })
    return ctx.attachments as LocalAttachmentStore
  }

  async function* chunks(...parts: Uint8Array[]): AsyncIterable<Uint8Array> {
    yield* parts
  }

  it('publishes an empty first stream once and reuses it on retry', async () => {
    const store = await service()
    fsControl.staged = 0
    const first = await store.saveFileStream({ data: chunks() })
    expect(await readFile(store.fileHostPath(first))).toHaveLength(0)
    expect(await store.saveFileStream({ data: chunks() })).toEqual(first)
    expect(fsControl.staged).toBe(1)
  })

  it('reuses a renamed stream across chunk boundaries and keeps the last successful upload after cancellation', async () => {
    const store = await service()
    const data = Buffer.alloc(131073, 7)
    const first = await store.saveFileStream({ data: chunks(data), name: 'first.bin' })
    fsControl.staged = 0
    const controller = new AbortController()
    const reason = new Error('cancelled')
    async function* cancelled(): AsyncIterable<Uint8Array> {
      yield data.subarray(0, 9)
      controller.abort(reason)
      yield data.subarray(9)
    }
    await expect(store.saveFileStream({ data: cancelled(), signal: controller.signal })).rejects.toBe(reason)
    const next = await store.saveFileStream({ data: chunks(data.subarray(0, 4), data.subarray(4)), name: 'copy.bin' })
    expect(next.attachmentId).toBe(first.attachmentId)
    expect(fsControl.staged).toBe(0)
    expect(await readFile(store.fileHostPath(next))).toEqual(data)
  })

  it('replays only the matching prefix when an upload diverges, grows or ends earlier', async () => {
    const store = await service()
    const prefix = Buffer.alloc(65537, 1)
    await store.saveFile({ data: Buffer.concat([prefix, Buffer.of(2)]) })
    async function* changed(): AsyncIterable<Uint8Array> {
      const view = Buffer.from(prefix)
      yield view
      yield view.fill(3)
    }
    const replacement = await store.saveFileStream({ data: changed() })
    expect(await readFile(store.fileHostPath(replacement))).toEqual(Buffer.concat([prefix, Buffer.alloc(prefix.length, 3)]))
    const shorter = await store.saveFileStream({ data: chunks(prefix) })
    expect(await readFile(store.fileHostPath(shorter))).toEqual(prefix)
    const longer = await store.saveFileStream({ data: chunks(prefix, Uint8Array.of(4)) })
    expect(await readFile(store.fileHostPath(longer))).toEqual(Buffer.concat([prefix, Buffer.of(4)]))
    const empty = await store.saveFileStream({ data: chunks() })
    expect(await readFile(store.fileHostPath(empty))).toHaveLength(0)
  })

  it('keeps simultaneous uploads independent when both start from the same object', async () => {
    const store = await service()
    const data = Uint8Array.of(1, 2, 3, 4)
    const ref = await store.saveFile({ data, name: 'input' })
    const ready = Promise.withResolvers<undefined>()
    const finish = Promise.withResolvers<undefined>()
    async function* paused(): AsyncIterable<Uint8Array> {
      yield data
      ready.resolve(undefined)
      await finish.promise
    }
    fsControl.staged = 0
    const pending = store.saveFileStream({ data: paused(), name: 'input' })
    try {
      await ready.promise
      const next = await store.saveFileStream({ data: chunks(data, Buffer.of(5)), name: 'input' })
      expect(await readFile(store.fileHostPath(next))).toEqual(Buffer.of(1, 2, 3, 4, 5))
    } finally {
      finish.resolve(undefined)
      await expect(pending).resolves.toEqual(ref)
    }
    expect(fsControl.staged).toBe(1)
  })

  it('discards staged data if the previous object changes before its prefix can be copied', async () => {
    const store = await service()
    const data = Buffer.of(1, 2, 3)
    const ref = await store.saveFile({ data })
    async function* changed(): AsyncIterable<Uint8Array> {
      yield data
      await chmod(store.fileHostPath(ref), 0o600)
      await writeFile(store.fileHostPath(ref), Buffer.of(9))
      yield Buffer.of(4)
    }
    await expect(store.saveFileStream({ data: changed() })).rejects.toMatchObject({ code: 'ATTACHMENT_CORRUPT' })
    expect(await readdir(join(store.root, 'tmp'))).toEqual([])
  })

  it('stages normally if the last upload is missing or its path has been replaced by a directory', async () => {
    const store = await service()
    const data = Buffer.of(1, 2, 3)
    const ref = await store.saveFile({ data })
    const hex = ref.attachmentId.slice(7)
    const path = join(store.root, 'file-objects', hex.slice(0, 2), hex)
    await chmod(path, 0o600)
    await rm(path)
    const next = await saveFileStreamVerbatim(store.root, { data: chunks(Buffer.of(4)) }, ref)
    await mkdir(path)
    expect(await store.saveFileStream({ data: chunks(Buffer.of(4)) })).toEqual(next)
  })

  it('isolates the previous reference and reports a comparison defect', async () => {
    const store = await service()
    const data = Buffer.of(8)
    const ref = await store.saveFile({ data })
    ref.name = '../different'
    const cause = new Error('inspection failure')
    vi.mocked(lstat).mockRejectedValueOnce(cause)
    await expect(store.saveFileStream({ data: chunks(data) })).rejects.toMatchObject({ code: 'ATTACHMENT_WRITE_FAILED', cause })
    fsControl.staged = 0
    await store.saveFileStream({ data: chunks(data) })
    expect(fsControl.staged).toBe(0)
  })
})

describe('local attachment store', () => {
  it.each(['win32', 'linux'] as const)('avoids resetting an existing read-only %s object', async (host) => {
    const storageRoot = await root()
    const sha256 = createHash('sha256').update(PNG).digest('hex')
    const target = join(storageRoot, 'objects', sha256.slice(0, 2), sha256)
    await publishImmutableObject(storageRoot, target, PNG, sha256)
    const info = await stat(target)
    info.mode = (info.mode & ~0o7777) | (host === 'win32' ? 0o444 : 0o400)
    vi.mocked(lstat).mockResolvedValueOnce(info)
    vi.mocked(platform).mockReturnValueOnce(host)
    vi.mocked(chmod).mockClear()
    await publishImmutableObject(storageRoot, target, PNG, sha256)
    expect(chmod).not.toHaveBeenCalledWith(target, 0o400)
  })

  it.skipIf(process.platform === 'win32')('syncs every object ancestor up to the durable boundary before returning', async () => {
    const storageRoot = await root()
    const base = join(storageRoot, '..', '..')
    const sha256 = createHash('sha256').update(PNG).digest('hex')
    const objects = join(storageRoot, 'objects')
    const bucket = join(objects, sha256.slice(0, 2))
    fsControl.syncedDirectories.length = 0

    await saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY)

    // Each process first proves MISI_HOME durable all the way to the filesystem
    // root; existence alone cannot vouch for a concurrent creator's fsync.
    // Later directory creation can then stop at that process-proven boundary.
    expect(fsControl.syncedDirectories).toEqual([
      ...parentChainToRoot(base),
      // Staging precedes publication because the streamed digest selects the
      // target bucket only after every byte has been written.
      storageRoot,
      join(storageRoot, '..'),
      base,
      // bucket chain: every parent entry between the bucket and the boundary.
      objects,
      storageRoot,
      join(storageRoot, '..'),
      base,
      // publication: the settled object's bucket and its parent for the rename.
      bucket,
      objects,
    ])
  })

  it('creates and persists a missing nested home directory against the filesystem root', async () => {
    const storageRoot = join(await root(), 'home', 'attachments', 'v1')

    const ref = await saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY)

    await expect(readImageFile(storageRoot, ref)).resolves.toEqual({ ref, data: PNG })
  })

  it('publishes one private content-addressed object and deduplicates equal bytes', async () => {
    const storageRoot = await root()
    const first = await saveImageFile(storageRoot, {
      data: PNG, mediaType: 'image/png', name: '/private/tmp/pixel.png',
    }, LIMITS, POLICY)
    fsControl.staged = 0
    const second = await saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY)
    expect(fsControl.staged).toBe(0)
    const sha256 = createHash('sha256').update(PNG).digest('hex')
    const object = join(storageRoot, 'objects', sha256.slice(0, 2), sha256)

    expect(first).toEqual({
      attachmentId: `sha256:${sha256}`,
      mediaType: 'image/png',
      bytes: PNG.byteLength,
      width: 1,
      height: 1,
      name: 'pixel.png',
    })
    expect(second.attachmentId).toBe(first.attachmentId)
    expect(new Uint8Array(await readFile(object))).toEqual(PNG)
    if (process.platform !== 'win32') {
      expect((await stat(object)).mode & 0o777).toBe(0o400)
      expect((await stat(join(storageRoot, 'objects', sha256.slice(0, 2)))).mode & 0o777).toBe(0o700)
    }
    await chmod(object, 0o600)
    await saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY)
    if (process.platform !== 'win32') expect((await stat(object)).mode & 0o777).toBe(0o400)
    await expect(readImageFile(storageRoot, first)).resolves.toEqual({ ref: first, data: PNG })
  })

  it.each([
    { mediaType: 'image/jpeg' }, { bytes: PNG.byteLength + 1 }, { width: 2 }, { height: 2 },
  ] as const)('rejects supplied metadata that differs from stored bytes: %j', async (mismatch) => {
    const storageRoot = await root()
    const saved = await saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY)
    await expect(readImageFile(storageRoot, { ...saved, ...mismatch })).rejects.toMatchObject({ code: 'ATTACHMENT_CORRUPT' })
  })

  it('preserves supplied display fields while verifying stored image facts', async () => {
    const storageRoot = await root()
    const saved = await saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY)
    const supplied = { ...saved, name: 'display.png', originalDimensions: { width: 8, height: 8 } }
    await expect(readImageFile(storageRoot, supplied)).resolves.toEqual({ ref: supplied, data: PNG })
  })

  it('verifies the input and the existing object even on a staging-free retry', async () => {
    const storageRoot = await root()
    const sha256 = createHash('sha256').update(PNG).digest('hex')
    const target = join(storageRoot, 'objects', sha256.slice(0, 2), sha256)
    await publishImmutableObject(storageRoot, target, PNG, sha256)
    fsControl.staged = 0
    await expect(publishImmutableObject(storageRoot, target, new Uint8Array(PNG.length), sha256))
      .rejects.toMatchObject({ code: 'ATTACHMENT_CORRUPT' })
    await chmod(target, 0o600)
    await writeFile(target, new Uint8Array(PNG.length))
    await expect(publishImmutableObject(storageRoot, target, PNG, sha256))
      .rejects.toMatchObject({ code: 'ATTACHMENT_CORRUPT' })
    expect(fsControl.staged).toBe(0)
    expect(await readFile(target)).toEqual(Buffer.alloc(PNG.length))
  })

  it('rejects publication when the supplied digest does not match the staged bytes', async () => {
    const storageRoot = await root()
    const target = join(storageRoot, 'objects', '00', 'mismatch')
    await expect(publishImmutableObject(storageRoot, target, Uint8Array.of(1), '0'.repeat(64)))
      .rejects.toMatchObject({ code: 'ATTACHMENT_CORRUPT' })
    expect(await readdir(join(storageRoot, 'tmp'))).toEqual([])
  })

  it('reports an inspection error before staging a second object', async () => {
    const storageRoot = await root()
    const cause = Object.assign(new Error('cannot inspect object'), { code: 'EACCES' })
    vi.mocked(lstat).mockRejectedValueOnce(cause)
    await expect(saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY))
      .rejects.toMatchObject({ code: 'ATTACHMENT_WRITE_FAILED', cause })
  })

  it('verifies a concurrent publication after streaming and cleans up failed links', async () => {
    const storageRoot = await root()
    const sha256 = createHash('sha256').update(PNG).digest('hex')
    const bucket = join(storageRoot, 'objects', sha256.slice(0, 2))
    const target = join(bucket, sha256)
    async function* chunks(): AsyncIterable<Uint8Array> {
      yield PNG
    }
    await mkdir(bucket, { recursive: true })
    await writeFile(target, 'conflict')
    await expect(publishImmutableObjectStream(storageRoot, chunks(), () => target))
      .rejects.toMatchObject({ code: 'ATTACHMENT_CORRUPT' })
    await expect(publishImmutableObjectStream(storageRoot, chunks(), () => join(target, 'child')))
      .rejects.toMatchObject({ code: 'ATTACHMENT_WRITE_FAILED' })
    await writeFile(target, PNG)
    expect(await publishImmutableObjectStream(storageRoot, chunks(), () => target)).toEqual({ sha256, bytes: PNG.length })
    expect(await readdir(join(storageRoot, 'tmp'))).toEqual([])
  })

  it.skipIf(process.platform !== 'win32')('publishes a new object on Windows', async () => {
    const storageRoot = await root()

    const ref = await saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY)

    await expect(readImageFile(storageRoot, ref)).resolves.toEqual({ ref, data: PNG })
  })

  it('stores the normalized image of an oversized source and reads it back verified', async () => {
    const storageRoot = await root()
    const oversized = new Uint8Array(await sharp({
      create: { width: 4, height: 4, channels: 3, background: { r: 9, g: 9, b: 9 } },
    }).png().toBuffer())

    const saved = await saveImageFile(storageRoot, {
      data: oversized, mediaType: 'image/png', name: 'big.png',
    }, { ...LIMITS, maxImagePixels: 64 }, { maxPixels: POLICY.maxPixels, maxDimension: 2, maxBytes: 1024 * 1024 })

    expect(saved).toMatchObject({
      mediaType: 'image/jpeg',
      width: 2,
      height: 2,
      name: 'big.png',
      originalDimensions: { width: 4, height: 4 },
    })
    expect(saved.bytes).not.toBe(oversized.byteLength)
    const read = await readImageFile(storageRoot, saved)
    expect(read.data.byteLength).toBe(saved.bytes)
    expect(String(saved.attachmentId)).toBe(`sha256:${createHash('sha256').update(read.data).digest('hex')}`)
  })

  it('keeps admitted history readable after deployment limits become stricter', async () => {
    const storageRoot = await root()
    const ref = await saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY)

    await expect(readImageFile(storageRoot, ref)).resolves.toEqual({ ref, data: PNG })
  })

  it('forwards read cancellation to the filesystem and preserves its reason', async () => {
    const storageRoot = await root()
    const ref = await saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY)
    const controller = new AbortController()
    fsControl.readSignals.length = 0

    await expect(readImageFile(storageRoot, ref, controller.signal)).resolves.toEqual({ ref, data: PNG })
    expect(fsControl.readSignals).toEqual([controller.signal])

    const cancellation = new Error('attachment read cancelled')
    controller.abort(cancellation)
    await expect(readImageFile(storageRoot, ref, controller.signal)).rejects.toBe(cancellation)
  })

  it('rejects malformed bytes, mismatched declarations, byte limits, and decoded-pixel limits', async () => {
    const storageRoot = await root()
    await expect(saveImageFile(storageRoot, {
      data: new Uint8Array(0), mediaType: 'image/png',
    }, LIMITS, POLICY)).rejects.toMatchObject({ code: 'INVALID_IMAGE' })
    await expect(saveImageFile(storageRoot, {
      data: Uint8Array.of(1, 2, 3), mediaType: 'image/png',
    }, LIMITS, POLICY)).rejects.toMatchObject({ code: 'INVALID_IMAGE' })
    await expect(saveImageFile(storageRoot, {
      data: PNG, mediaType: 'image/jpeg',
    }, LIMITS, POLICY)).rejects.toMatchObject({ code: 'IMAGE_TYPE_MISMATCH' })
    await expect(saveImageFile(storageRoot, {
      data: PNG, mediaType: 'image/png',
    }, { ...LIMITS, maxImageBytes: 1 }, POLICY)).rejects.toMatchObject({ code: 'IMAGE_TOO_LARGE' })

    const wide = new Uint8Array(await sharp({
      create: { width: 5, height: 5, channels: 4, background: { r: 0, g: 0, b: 0, alpha: 1 } },
    }).png().toBuffer())
    await expect(saveImageFile(storageRoot, {
      data: wide, mediaType: 'image/png',
    }, LIMITS, POLICY)).rejects.toMatchObject({ code: 'IMAGE_TOO_MANY_PIXELS' })
    await expect(saveImageFile(storageRoot, {
      data: wide, mediaType: 'image/png',
    }, { ...LIMITS, maxImagePixels: 25, maxImageDimension: 4 }, POLICY)).rejects.toMatchObject({ code: 'IMAGE_DIMENSION_TOO_LARGE' })
    const unnamed = await saveImageFile(storageRoot, {
      data: PNG, mediaType: 'image/png', name: '\u0000',
    }, LIMITS, POLICY)
    expect(unnamed).not.toHaveProperty('name')
  })

  it('fails closed when an object is missing, corrupted, or addressed by an invalid reference', async () => {
    const storageRoot = await root()
    const ref = await saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY)
    const sha256 = String(ref.attachmentId).slice('sha256:'.length)
    const object = join(storageRoot, 'objects', sha256.slice(0, 2), sha256)
    await chmod(object, 0o600)
    await writeFile(object, Uint8Array.of(1, 2, 3))
    await expect(readImageFile(storageRoot, ref))
      .rejects.toMatchObject({ code: 'ATTACHMENT_CORRUPT' })
    await expect(readImageFile(storageRoot, { ...ref, attachmentId: 'bad' as never }))
      .rejects.toMatchObject({ code: 'INVALID_ATTACHMENT_REF' })

    const missingRoot = await root()
    await mkdir(missingRoot, { recursive: true })
    await expect(readImageFile(missingRoot, ref))
      .rejects.toMatchObject({ code: 'ATTACHMENT_NOT_FOUND' })

    const unreadableRoot = await root()
    const target = join(unreadableRoot, 'objects', sha256.slice(0, 2), sha256)
    await mkdir(target, { recursive: true })
    await expect(readImageFile(unreadableRoot, ref))
      .rejects.toMatchObject({ code: 'ATTACHMENT_READ_FAILED' })
  })

  it('rejects conflicting existing objects and reference metadata mismatches', async () => {
    const storageRoot = await root()
    const sha256 = createHash('sha256').update(PNG).digest('hex')
    const target = join(storageRoot, 'objects', sha256.slice(0, 2), sha256)
    await mkdir(join(storageRoot, 'objects', sha256.slice(0, 2)), { recursive: true })
    await writeFile(target, Uint8Array.of(1, 2, 3))
    await expect(saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY))
      .rejects.toMatchObject({ code: 'ATTACHMENT_CORRUPT' })

    await writeFile(target, PNG)
    const ref = await saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY)
    await expect(readImageFile(storageRoot, { ...ref, width: ref.width + 1 }))
      .rejects.toMatchObject({ code: 'ATTACHMENT_CORRUPT' })
  })

  it('maps unexpected publication failures to a stable storage error', async () => {
    const storageRoot = await root()
    const sha256 = createHash('sha256').update(PNG).digest('hex')
    const target = join(storageRoot, 'objects', sha256.slice(0, 2), sha256)
    await mkdir(target, { recursive: true })

    await expect(saveImageFile(storageRoot, { data: PNG, mediaType: 'image/png' }, LIMITS, POLICY))
      .rejects.toMatchObject({ code: 'ATTACHMENT_WRITE_FAILED' })
  })

  it('rejects prepared bytes that no longer match their content-addressed reference', async () => {
    const storageRoot = await root()
    const prepared = await prepareImageFile({ data: PNG, mediaType: 'image/png' }, LIMITS, POLICY)

    await expect(commitPreparedImageFile(storageRoot, {
      ...prepared,
      data: Uint8Array.of(...prepared.data, 0),
    })).rejects.toMatchObject({ code: 'ATTACHMENT_CORRUPT' })
  })
})
