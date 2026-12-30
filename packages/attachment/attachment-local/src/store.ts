/** Content-addressed, owner-private local attachment storage. */

import { createHash, randomUUID } from 'node:crypto'
import { constants, createReadStream } from 'node:fs'
import { chmod, link, lstat, mkdir, open, readFile, unlink } from 'node:fs/promises'
import type { FileHandle } from 'node:fs/promises'
import { platform } from 'node:os'
import { dirname, join, parse, resolve } from 'node:path'
import { AttachmentError } from '@deepseek-ai/dsh-attachment'
import type { AttachmentId } from '@deepseek-ai/dsh-attachment/types'
import { brandString } from '@deepseek-ai/dsh-brand'
import type {
  ImageAttachmentLimits,
  ImageAttachmentRef,
  SaveImageAttachment,
  StoredImageAttachment,
} from '@deepseek-ai/dsh-attachment'
import { normalizeImage } from './normalization.ts'
import type { NormalizationPolicy } from './normalization.ts'
import { detectImage, probeImage } from './image.ts'
import type { DetectedImage } from './image.ts'

const ID_PATTERN = /^sha256:([a-f0-9]{64})$/
const durableHomes = new Set<string>()
const probedImageMetadata = new WeakMap<Uint8Array, DetectedImage>()

/**
 * Return header metadata already probed for an immutable image buffer read by {@link readImageFile}.
 * @param data - image byte buffer returned from {@link readImageFile}.
 * @returns cached header metadata, or undefined when the buffer was not verified here.
 */
export function probedImageMetadataOf(data: Uint8Array): DetectedImage | undefined {
  return probedImageMetadata.get(data)
}

function digest(data: Uint8Array): string {
  return createHash('sha256').update(data).digest('hex')
}

function displayName(value: string | undefined): string | undefined {
  if (value === undefined) return undefined
  // Strip both separator styles by hand: a POSIX host treats `\` as an
  // ordinary character, so path.basename would keep a Windows client's full
  // local path and leak it into the reference and the session log.
  const leaf = value.slice(Math.max(value.lastIndexOf('/'), value.lastIndexOf('\\')) + 1)
  const clean = leaf.replace(/[\u0000-\u001f\u007f]/g, '').trim().slice(0, 255)
  return clean === '' ? undefined : clean
}

function ensureReference(ref: ImageAttachmentRef): string {
  const match = ID_PATTERN.exec(String(ref.attachmentId))
  if (match?.[1] === undefined) throw new AttachmentError('Attachment reference is invalid.', 'INVALID_ATTACHMENT_REF')
  return match[1]
}

/**
 * Derive the absolute immutable-object path for one normalized attachment.
 * @param root - absolute `MISI_HOME/attachments/v1` root.
 * @param ref - durable normalized attachment reference.
 * @returns provider-local path without reading the object.
 */
export function normalizedImagePath(root: string, ref: ImageAttachmentRef): string {
  const sha256 = ensureReference(ref)
  return join(root, 'objects', sha256.slice(0, 2), sha256)
}

async function inspectMetadata(
  data: Uint8Array,
  declaredMediaType: ImageAttachmentRef['mediaType'],
  limits: ImageAttachmentLimits,
): Promise<DetectedImage> {
  if (data.byteLength === 0) throw new AttachmentError('Image is empty.', 'INVALID_IMAGE')
  const detected = await detectImage(data, { maxPixels: limits.maxImagePixels, maxDimension: limits.maxImageDimension })
  if (detected.mediaType !== declaredMediaType) throw new AttachmentError('Declared image type does not match its bytes.', 'IMAGE_TYPE_MISMATCH')
  return detected
}

/**
 * Run the full admission policy for one image without touching storage,
 * including normalization: a batch whose members all validate cannot later
 * be refused by the normalized image byte cap during publication.
 * @param input - encoded bytes and declared metadata.
 * @param limits - resolved source admission policy.
 * @param policy - resolved normalization policy.
 * @returns completion after the raster has been decoded and its normalized version proven to fit.
 */
export async function validateImageFile(
  input: SaveImageAttachment,
  limits: ImageAttachmentLimits,
  policy: NormalizationPolicy,
): Promise<void> {
  await prepareImageFile(input, limits, policy)
}

/** Fully prepared normalized object, verified before any batch member is persisted. */
export interface PreparedImageFile {
  /** Deterministic normalized bytes whose digest is {@link ref.attachmentId}. */
  data: Uint8Array
  /** Durable reference describing {@link data}. */
  ref: ImageAttachmentRef
}

/**
 * Decode, normalize, and verify one submitted image without touching storage.
 * @param input - submitted encoded bytes and declared media type.
 * @param limits - source admission policy.
 * @param policy - independent normalization policy.
 * @returns immutable reference facts beside bytes ready for atomic publication.
 */
export async function prepareImageFile(
  input: SaveImageAttachment,
  limits: ImageAttachmentLimits,
  policy: NormalizationPolicy,
): Promise<PreparedImageFile> {
  if (input.data.byteLength > limits.maxImageBytes) {
    throw new AttachmentError('Image exceeds the configured byte limit.', 'IMAGE_TOO_LARGE')
  }
  const detected = await inspectMetadata(input.data, input.mediaType, limits)
  const normalized = await normalizeImage(input.data, detected, policy)
  const sha256 = digest(normalized.data)
  const name = displayName(input.name)
  const downscaled = detected.width !== normalized.width || detected.height !== normalized.height
  return {
    data: normalized.data,
    ref: {
      attachmentId: brandString<AttachmentId>(`sha256:${sha256}`),
      mediaType: normalized.mediaType,
      width: normalized.width,
      height: normalized.height,
      bytes: normalized.data.byteLength,
      ...(name !== undefined ? { name } : {}),
      ...downscaled ? { originalDimensions: { width: detected.width, height: detected.height } } : {},
    },
  }
}

/**
 * Make a directory's entries durable (fsync on a read-only directory handle).
 * A synced file alone does not survive a crash when its directory entry never
 * reached storage, so the publication directory is synced before a durable
 * reference is reported.
 */
async function syncDirectory(path: string): Promise<void> {
  /* v8 ignore next -- Windows cannot open directory handles; NTFS metadata journaling owns entry durability there. */
  if (process.platform === 'win32') return
  /* v8 ignore start -- Windows cannot exercise directory fsync; POSIX behavior tests enforce this peer. */
  const handle = await open(path, constants.O_RDONLY)
  try {
    await handle.sync()
  } finally {
    await handle.close()
  }
  /* v8 ignore stop */
}

/**
 * Create one private directory tree and persist every ancestor entry up to a
 * caller-vouched durable boundary. The walk deliberately ignores what mkdir
 * reports as newly created: a concurrent first save can create a level this
 * process then merely observes, so "already existed" is not "already durable"
 * — the entry may still be unsynced in the creator, and a crash would drop a
 * directory the session checkpoint already references. Re-syncing a durable
 * entry is harmless; skipping an unsynced one is not.
 * @param path - absolute directory to create.
 * @param boundary - absolute ancestor the caller vouches is already durable.
 */
async function ensureDurableDirectory(path: string, boundary: string): Promise<void> {
  const target = resolve(path)
  const stop = resolve(boundary)
  await mkdir(target, { recursive: true, mode: 0o700 })
  await chmod(target, 0o700)
  let level = target
  while (level !== stop) {
    const parent = dirname(level)
    await syncDirectory(parent)
    /* v8 ignore next -- filesystem-root guard: callers pass a boundary that is an ancestor of path, so the walk reaches it first. */
    if (parent === level) return
    level = parent
  }
}

/**
 * Establish this process's proof that one MISI_HOME entry and every ancestor
 * below the filesystem root are durable. Mere existence is insufficient: a
 * concurrent process may have created the directory but not synced its parent.
 */
async function ensureDurableHome(path: string): Promise<string> {
  const home = resolve(path)
  if (!durableHomes.has(home)) {
    await ensureDurableDirectory(home, parse(home).root)
    durableHomes.add(home)
  }
  return home
}

/**
 * Publish one already verified normalized image below a versioned attachment root.
 * @param root - absolute `MISI_HOME/attachments/v1` root.
 * @param prepared - deterministic normalized bytes and reference.
 * @returns durable content-addressed normalized image reference.
 */
export async function commitPreparedImageFile(
  root: string,
  prepared: PreparedImageFile,
): Promise<ImageAttachmentRef> {
  const normalized = prepared.data
  const sha256 = ensureReference(prepared.ref)
  if (digest(normalized) !== sha256 || normalized.byteLength !== prepared.ref.bytes) {
    throw new AttachmentError('Prepared attachment bytes do not match their reference.', 'ATTACHMENT_CORRUPT')
  }
  await publishImmutableObject(root, normalizedImagePath(root, prepared.ref), normalized, sha256)
  return prepared.ref
}

/**
 * Reuse a verified immutable object or publish it by linking a synced staging file.
 * Both paths establish read-only access and durable directory entries.
 * @param root - absolute `MISI_HOME/attachments/v1` root.
 * @param target - absolute final object path below `root`.
 * @param data - exact object bytes whose digest is `sha256`.
 * @param sha256 - hex digest the stored bytes must match on deduplication.
 */
export async function publishImmutableObject(
  root: string,
  target: string,
  data: Uint8Array,
  sha256: string,
): Promise<void> {
  if (await reuseObject(root, target, sha256, data.byteLength, data)) return
  await publishImmutableObjectStream(root, [data], (actual) => {
    if (actual !== sha256) throw new AttachmentError('Attachment bytes do not match their publication digest.', 'ATTACHMENT_CORRUPT')
    return target
  })
}

/** An upload may share another writer's first publication only after verifying the stored bytes. */
async function reuseObject(
  root: string, target: string, sha256: string, bytes: number, input?: Uint8Array, signal?: AbortSignal,
): Promise<boolean> {
  try {
    const existing = await lstat(target)
    if (!existing.isFile()) throw new AttachmentError('Attachment target is not a regular file.', 'ATTACHMENT_WRITE_FAILED')
    if (existing.size !== bytes || (input && digest(input) !== sha256) || await digestFile(target, signal) !== sha256) {
      throw new AttachmentError('Stored attachment failed integrity verification.', 'ATTACHMENT_CORRUPT')
    }
    const boundary = await ensureDurableHome(dirname(dirname(resolve(root))))
    await ensureDurableDirectory(dirname(target), boundary)
    await finishPublication(root, target, existing.mode)
    return true
  } catch (error) {
    signal?.throwIfAborted()
    if (error instanceof Error && 'code' in error && error.code === 'ENOENT') return false
    if (error instanceof AttachmentError) throw error
    throw new AttachmentError('Unable to persist attachment.', 'ATTACHMENT_WRITE_FAILED', { cause: error })
  }
}

/** The previous upload is an optional source of matching bytes, never an authority for the new digest. */
interface PreviousUpload {
  file: FileHandle
  buffer: Buffer
}

async function openPrevious(path: string): Promise<PreviousUpload | undefined> {
  try {
    if (!(await lstat(path)).isFile()) return undefined
    return { buffer: Buffer.allocUnsafe(64 * 1024), file: await open(path, 'r') }
  } catch (error) {
    if (error instanceof Error && 'code' in error) return undefined
    throw error
  }
}

/** Read a previously published range with one scratch buffer, including short reads. */
async function* previousBytes(
  { file, buffer }: PreviousUpload, offset: number, length: number, signal?: AbortSignal,
): AsyncIterable<Buffer> {
  while (length > 0) {
    signal?.throwIfAborted()
    const { bytesRead } = await file.read(buffer, 0, Math.min(buffer.length, length), offset)
    if (bytesRead === 0) return
    yield buffer.subarray(0, bytesRead)
    offset += bytesRead
    length -= bytesRead
  }
}

async function matchesChunk(
  previous: PreviousUpload, offset: number, chunk: Uint8Array, signal?: AbortSignal,
): Promise<boolean> {
  let compared = 0
  for await (const part of previousBytes(previous, offset, chunk.length, signal)) {
    if (!part.equals(chunk.subarray(compared, compared + part.length))) return false
    compared += part.length
  }
  return compared === chunk.length
}

/** Digest and byte count produced while streaming one immutable object. */
export interface StreamedImmutableObject {
  readonly sha256: string
  readonly bytes: number
}

interface StagingFile {
  path: string
  boundary: string
  handle: FileHandle
}

async function openStagingFile(root: string): Promise<StagingFile> {
  const boundary = await ensureDurableHome(dirname(dirname(resolve(root))))
  const staging = join(root, 'tmp')
  await ensureDurableDirectory(staging, boundary)
  const path = join(staging, randomUUID())
  const handle = await open(path, constants.O_CREAT | constants.O_EXCL | constants.O_WRONLY, 0o600)
  return { path, boundary, handle }
}

/**
 * Compare a possible retry in bounded chunks. On divergence, stage the verified prefix and the remaining input.
 * @param root - absolute `MISI_HOME/attachments/v1` root.
 * @param data - exact object bytes in order.
 * @param targetFor - derive the final absolute target from the completed digest and byte count.
 * @param signal - optional cancellation for source reads and storage writes.
 * @param previousPath - canonical object of the store's previous upload, if available.
 * @returns digest and exact byte count of the published object.
 */
export async function publishImmutableObjectStream(
  root: string,
  data: AsyncIterable<Uint8Array> | Iterable<Uint8Array>,
  targetFor: (sha256: string, bytes: number) => string,
  signal?: AbortSignal,
  previousPath?: string,
): Promise<StreamedImmutableObject> {
  const hash = createHash('sha256')
  let bytes = 0
  let staged: StagingFile | undefined
  let previous: PreviousUpload | undefined

  async function copyPrefix(output: FileHandle, source: PreviousUpload): Promise<void> {
    if (bytes > 0) {
      const copied = createHash('sha256')
      for await (const part of previousBytes(source, 0, bytes, signal)) {
        await output.writeFile(part, { signal })
        copied.update(part)
      }
      if (copied.digest('hex') !== hash.copy().digest('hex')) {
        throw new AttachmentError('Previous attachment changed during upload. Retry the upload.', 'ATTACHMENT_CORRUPT')
      }
    }
    await source.file.close()
    previous = undefined
  }

  try {
    signal?.throwIfAborted()
    if (previousPath !== undefined) previous = await openPrevious(previousPath)
    for await (const chunk of data) {
      signal?.throwIfAborted()
      if (!staged && !(previous && await matchesChunk(previous, bytes, chunk, signal))) {
        staged = await openStagingFile(root)
        if (previous) await copyPrefix(staged.handle, previous)
      }
      if (staged) await staged.handle.writeFile(chunk, { signal })
      hash.update(chunk)
      bytes += chunk.byteLength
    }
    signal?.throwIfAborted()
    const sha256 = hash.copy().digest('hex')
    const target = targetFor(sha256, bytes)
    if (!staged) {
      if (await reuseObject(root, target, sha256, bytes, undefined, signal)) return { sha256, bytes }
      staged = await openStagingFile(root)
      if (previous) await copyPrefix(staged.handle, previous)
    }
    const { path, handle, boundary } = staged
    signal?.throwIfAborted()
    await handle.sync()
    signal?.throwIfAborted()
    await handle.close()
    staged = undefined
    await publishStagedObject(root, target, { path, boundary, sha256, bytes })
    return { sha256, bytes }
  } catch (error) {
    if (staged) {
      await staged.handle.close().catch(
        /* v8 ignore next -- Close failure is superseded by the operation that entered cleanup. */
        () => {},
      )
      await removeTemporary(staged.path)
    }
    signal?.throwIfAborted()
    if (error instanceof AttachmentError) throw error
    throw new AttachmentError('Unable to persist attachment.', 'ATTACHMENT_WRITE_FAILED', { cause: error })
  } finally {
    await previous?.file.close()
  }
}

/**
 * Publish another durable hard-link name for an existing immutable object.
 * @param root - absolute versioned attachment root.
 * @param source - existing content-addressed object below `root`.
 * @param target - new alias below `root`.
 * @param sha256 - expected object digest for an existing-target race.
 */
export async function publishImmutableAlias(
  root: string,
  source: string,
  target: string,
  sha256: string,
): Promise<void> {
  const parent = dirname(target)
  try {
    const boundary = await ensureDurableHome(dirname(dirname(resolve(root))))
    await ensureDurableDirectory(parent, boundary)
    try {
      await link(source, target)
    } catch (error) {
      /* v8 ignore next -- Private same-filesystem directories make EEXIST the only recoverable link race. */
      if (!(error instanceof Error && 'code' in error && error.code === 'EEXIST')) throw error
      if (await digestFile(target) !== sha256) {
        throw new AttachmentError('Stored attachment failed integrity verification.', 'ATTACHMENT_CORRUPT')
      }
    }
    await finishPublication(root, target)
  } catch (error) {
    if (error instanceof AttachmentError) throw error
    throw new AttachmentError('Unable to persist attachment.', 'ATTACHMENT_WRITE_FAILED', { cause: error })
  }
}

interface StagedImmutableObject extends StreamedImmutableObject {
  readonly path: string
  readonly boundary: string
}

async function publishStagedObject(
  root: string,
  target: string,
  staged: StagedImmutableObject,
): Promise<void> {
  const parent = dirname(target)
  try {
    await ensureDurableDirectory(parent, staged.boundary)
    try {
      await link(staged.path, target)
    } catch (error) {
      /* v8 ignore next -- Private same-filesystem directories make EEXIST the only recoverable link race. */
      if (!(error instanceof Error && 'code' in error && error.code === 'EEXIST')) throw error
      if (await digestFile(target) !== staged.sha256) {
        throw new AttachmentError('Stored attachment failed integrity verification.', 'ATTACHMENT_CORRUPT')
      }
    }
    // Windows shares the read-only attribute across hard links and refuses to
    // unlink either name once it is set, so discard the staging name first.
    await unlink(staged.path)
    await finishPublication(root, target)
  } catch (error) {
    await removeTemporary(staged.path)
    if (error instanceof AttachmentError) throw error
    throw new AttachmentError('Unable to persist attachment.', 'ATTACHMENT_WRITE_FAILED', { cause: error })
  }
}

/** Another writer's link can be visible before it has synced the directory. */
async function finishPublication(root: string, target: string, mode?: number): Promise<void> {
  const readOnly = platform() === 'win32' ? 0o444 : 0o400
  if (mode === undefined || (mode & 0o7777) !== readOnly) await chmod(target, 0o400)
  const stop = resolve(root)
  for (let level = dirname(target); level !== stop; level = dirname(level)) {
    await syncDirectory(level)
    /* v8 ignore next -- filesystem-root guard: targets sit below root, so the walk reaches `stop` first. */
    if (dirname(level) === level) break
  }
}

async function digestFile(path: string, signal?: AbortSignal): Promise<string> {
  const hash = createHash('sha256')
  for await (const chunk of createReadStream(path, { signal }) as AsyncIterable<Buffer>) hash.update(chunk)
  return hash.digest('hex')
}

async function removeTemporary(path: string): Promise<void> {
  await unlink(path).catch(
    /* v8 ignore next -- Cleanup can observe a staging name already removed after successful linking. */
    (cleanupError: unknown) => {
      /* v8 ignore next -- Any cleanup failure except an absent staging name must remain visible. */
      if (!(cleanupError instanceof Error && 'code' in cleanupError && cleanupError.code === 'ENOENT')) throw cleanupError
    },
  )
}

/**
 * Decode and normalize one image once, then publish the prepared object.
 * @param root - absolute `MISI_HOME/attachments/v1` root.
 * @param input - submitted encoded bytes and declared media type.
 * @param limits - resolved source admission policy.
 * @param policy - resolved normalization policy.
 * @returns durable content-addressed normalized image reference.
 */
export async function saveImageFile(
  root: string,
  input: SaveImageAttachment,
  limits: ImageAttachmentLimits,
  policy: NormalizationPolicy,
): Promise<ImageAttachmentRef> {
  return commitPreparedImageFile(root, await prepareImageFile(input, limits, policy))
}

/**
 * Read and verify one content-addressed image.
 * @param root - absolute `MISI_HOME/attachments/v1` root.
 * @param ref - supplied image reference; display fields are returned unchanged.
 * @param signal - optional cancellation for filesystem and verification work.
 * @returns verified bytes and reference.
 * @throws the signal reason when aborted, or an AttachmentError when verification fails.
 */
export async function readImageFile(
  root: string,
  ref: ImageAttachmentRef,
  signal?: AbortSignal,
): Promise<StoredImageAttachment> {
  signal?.throwIfAborted()
  const sha256 = ensureReference(ref)
  let data: Uint8Array
  try {
    data = new Uint8Array(await readFile(normalizedImagePath(root, ref), { signal }))
  } catch (error) {
    signal?.throwIfAborted()
    if (error instanceof Error && 'code' in error && error.code === 'ENOENT') throw new AttachmentError('Attachment object is missing.', 'ATTACHMENT_NOT_FOUND')
    throw new AttachmentError('Unable to read image attachment.', 'ATTACHMENT_READ_FAILED', { cause: error })
  }
  signal?.throwIfAborted()
  if (digest(data) !== sha256) throw new AttachmentError('Stored attachment failed integrity verification.', 'ATTACHMENT_CORRUPT')
  // The digest proves these are the exact bytes admission fully decoded, so
  // the read path only re-derives the header fields (no raster decode, no
  // per-request pixel amplification on history replay).
  const metadata = await probeImage(data)
  signal?.throwIfAborted()
  if (metadata.mediaType !== ref.mediaType || data.byteLength !== ref.bytes
    || metadata.width !== ref.width || metadata.height !== ref.height) {
    throw new AttachmentError('Stored attachment metadata does not match its reference.', 'ATTACHMENT_CORRUPT')
  }
  probedImageMetadata.set(data, metadata)
  return { ref, data }
}
