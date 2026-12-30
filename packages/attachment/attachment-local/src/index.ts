/** Local durable attachment backend rooted below `MISI_HOME`. @module @deepseek-ai/dsh-attachment-local */

import { join } from 'node:path'
import { Context } from '@deepseek-ai/cordis'
import z from '@deepseek-ai/schemastery'
import { AttachmentStore } from '@deepseek-ai/dsh-attachment'
import type {
  FileAttachmentRef,
  ImageAttachmentLimits,
  ImageAttachmentRef,
  ImageRequestTarget,
  RequestImageAttachment,
  SaveFileAttachment,
  SaveFileStreamAttachment,
  SaveImageAttachment,
  StoredImageAttachment,
} from '@deepseek-ai/dsh-attachment'
import { dshCachePath, resolveDshHome } from '@deepseek-ai/dsh-home-paths'
import {
  MIB,
  parseMemoryTier,
  readHostMemoryInput,
  resolveMemoryProfile,
  type MemoryTier,
} from '@deepseek-ai/dsh-memory-profile'
import type { NormalizationPolicy } from './normalization.ts'
import { CompressionLimiter, compressionFailure } from './compression-limiter.ts'
import { commitPreparedImageFile, normalizedImagePath, prepareImageFile, readImageFile, validateImageFile } from './store.ts'
import {
  readFileStreamVerbatim, saveFileStreamVerbatim, saveFileVerbatim, storedFilePath,
} from './file-store.ts'
import { readRequestImageFile, requestImageVariantId } from './request-image.ts'
import type { RequestImageResizePolicy } from './request-image.ts'

export { canPassThroughNormalization, normalizeImage } from './normalization.ts'
export type { NormalizedImage, NormalizationPolicy } from './normalization.ts'
export { commitPreparedImageFile, prepareImageFile, readImageFile, saveImageFile, validateImageFile } from './store.ts'
export type { PreparedImageFile } from './store.ts'
export { readRequestImageFile, requestImageVariantId } from './request-image.ts'
export type { RequestImageResizePolicy } from './request-image.ts'

/** Default maximum encoded bytes for one submitted image; oversized sources are refused, not shrunk. */
export const DEFAULT_MAX_IMAGE_BYTES = 50 * 1024 * 1024
/** Default maximum images in one prompt. */
export const DEFAULT_MAX_IMAGES_PER_MESSAGE = 20
/** Default maximum aggregate image bytes in one prompt. */
export const DEFAULT_MAX_MESSAGE_IMAGE_BYTES = 200 * 1024 * 1024
/** Default maximum intrinsic pixels for one submitted image. */
export const DEFAULT_MAX_IMAGE_PIXELS = 64_000_000
/**
 * Default per-side pixel cap for one submitted image: the largest side a JPEG
 * can carry. Normalization downscales a long side, so by default the
 * decoded-pixel limit alone bounds admission.
 */
export const DEFAULT_MAX_IMAGE_DIMENSION = 65_535
/**
 * Default total-pixel budget of the stored normalized image. A larger source
 * is admitted and downscaled proportionally, so admission bounds what rides
 * every later model request without refusing ordinary large sources; extreme
 * aspect ratios keep their short-edge resolution instead of collapsing under
 * a long-edge rule.
 */
export const DEFAULT_NORMALIZED_IMAGE_MAX_PIXELS = 2048 * 2048
/** Default long-edge cap of the stored normalized image, applied after the total-pixel budget. */
export const DEFAULT_NORMALIZED_IMAGE_MAX_DIMENSION = 8192
/** Default encoded-byte target for one stored normalized image. */
export const DEFAULT_NORMALIZED_IMAGE_MAX_BYTES = 4 * 1024 * 1024
/** Conservative default number of simultaneous native image transformations per store. */
export const DEFAULT_IMAGE_COMPRESSION_CONCURRENCY = 2
/** Maximum configurable native image transformations per store. */
export const MAX_IMAGE_COMPRESSION_CONCURRENCY = 8

const DEFAULT_REQUEST_IMAGE_MIN_SHRINK_FACTOR = 1.1
const DEFAULT_REQUEST_IMAGE_BYTE_HEADROOM = 0.95

const REQUEST_IMAGE_CACHE_MAX_BYTES_BY_TIER: Record<MemoryTier, number> = {
  low: 16 * MIB,
  balanced: 32 * MIB,
  high: 64 * MIB,
}

/**
 * Resolve the tier-scaled default byte cap for the in-memory request-image
 * variant LRU from host memory or `DSH_MEMORY_TIER`.
 * @param env - Environment checked for `DSH_MEMORY_TIER`.
 * @returns Default byte ceiling (`16 MiB` low, `32 MiB` balanced, `64 MiB` high).
 */
export function resolveRequestImageCacheMaxBytes(env: NodeJS.ProcessEnv = process.env): number {
  let tierOverride: MemoryTier | undefined
  try {
    tierOverride = parseMemoryTier(env.DSH_MEMORY_TIER)
  } catch (_invalidEnvTier) {
    // Ignore malformed environment overrides so LocalAttachmentStore still boots.
  }
  const profile = resolveMemoryProfile({ ...readHostMemoryInput(), tierOverride })
  return REQUEST_IMAGE_CACHE_MAX_BYTES_BY_TIER[profile.tier]
}

function requestImageMemoryCacheKey(variantId: string, ref: ImageAttachmentRef): string {
  return `${variantId}|${ref.mediaType}|${String(ref.width)}|${String(ref.height)}|${String(ref.bytes)}`
}

/** Local attachment backend configuration. */
export interface Config {
  /** Explicit harness home; omitted follows `MISI_HOME`, then `~/.misi`. */
  dshHome?: string
  /** Maximum encoded bytes accepted for one submitted image. Default: 50 MiB. */
  maxImageBytes?: number
  /** Maximum image count accepted in one submitted message. Default: 20. */
  maxImagesPerMessage?: number
  /** Maximum aggregate encoded image bytes accepted in one submitted message. Default: 200 MiB. */
  maxMessageImageBytes?: number
  /** Maximum intrinsic width multiplied by height accepted for one submitted image. Default: 64,000,000. */
  maxImagePixels?: number
  /** Maximum intrinsic width and maximum intrinsic height accepted for one submitted image. Default: 65,535px. */
  maxImageDimension?: number
  /** Total-pixel budget of the stored provider-independent normalized image. */
  normalizedImageMaxPixels?: number
  /** Long-edge pixel cap of the stored provider-independent normalized image, applied after the total-pixel budget. */
  normalizedImageMaxDimension?: number
  /**
   * Encoded-byte target of the stored provider-independent normalized image;
   * the smallest quality-ladder output is kept when no quality fits.
   */
  normalizedImageMaxBytes?: number
  /** Maximum simultaneous normalization or request-image transformations in this service instance. */
  imageCompressionConcurrency?: number
  /** Minimum long-edge shrink divisor after a request image exceeds its hard byte limit; must be greater than one. Default: 1.1. */
  requestImageMinShrinkFactor?: number
  /** Fraction of the hard byte limit used to estimate the next request-image size; in (0, 1]. Default: 0.95. */
  requestImageByteHeadroom?: number
  /**
   * Maximum encoded bytes retained in the in-memory request-image variant LRU.
   * Zero disables in-memory caching; omitted scales by host memory tier (16 MiB low, 32 MiB balanced, 64 MiB high).
   */
  requestImageCacheMaxBytes?: number
}

function abortReason(signal: AbortSignal): Error {
  const reason: unknown = signal.reason
  return reason instanceof Error
    ? reason
    : new Error('Attachment request cancelled with a non-Error reason.', { cause: reason })
}

class SharedRequest<T> {
  readonly controller = new AbortController()
  readonly promise: Promise<T>
  private settled = false
  private waiters = 0

  constructor(start: (signal: AbortSignal) => Promise<T>) {
    this.promise = start(this.controller.signal).finally(() => {
      this.settled = true
    })
  }

  wait(signal?: AbortSignal): Promise<T> {
    signal?.throwIfAborted()
    this.waiters += 1
    if (signal === undefined) {
      return this.promise.finally(() => {
        this.release(false)
      })
    }
    let released = false
    const release = (cancelled: boolean): void => {
      if (released) return
      released = true
      this.release(cancelled, signal)
    }
    return new Promise<T>((resolve, reject) => {
      const abort = (): void => {
        release(true)
        reject(abortReason(signal))
      }
      signal.addEventListener('abort', abort, { once: true })
      void this.promise.then((value) => {
        signal.removeEventListener('abort', abort)
        release(false)
        resolve(value)
      }, (error: unknown) => {
        signal.removeEventListener('abort', abort)
        release(false)
        reject(compressionFailure(error))
      })
    })
  }

  private release(cancelled: boolean, signal?: AbortSignal): void {
    this.waiters -= 1
    if (cancelled && this.waiters === 0 && !this.settled && signal !== undefined) {
      this.controller.abort(abortReason(signal))
    }
  }
}

/** Persistent content-addressed local attachment store. */
export class LocalAttachmentStore extends AttachmentStore {
  static Config: z<Config> = z.object({
    dshHome: z.string(),
    maxImageBytes: z.number().step(1).min(1).default(DEFAULT_MAX_IMAGE_BYTES),
    maxImagesPerMessage: z.number().step(1).min(1).default(DEFAULT_MAX_IMAGES_PER_MESSAGE),
    maxMessageImageBytes: z.number().step(1).min(1).default(DEFAULT_MAX_MESSAGE_IMAGE_BYTES),
    maxImagePixels: z.number().step(1).min(1).default(DEFAULT_MAX_IMAGE_PIXELS),
    maxImageDimension: z.number().step(1).min(1).default(DEFAULT_MAX_IMAGE_DIMENSION),
    normalizedImageMaxPixels: z.number().step(1).min(1).default(DEFAULT_NORMALIZED_IMAGE_MAX_PIXELS),
    normalizedImageMaxDimension: z.number().step(1).min(1).default(DEFAULT_NORMALIZED_IMAGE_MAX_DIMENSION),
    normalizedImageMaxBytes: z.number().step(1).min(1).default(DEFAULT_NORMALIZED_IMAGE_MAX_BYTES),
    requestImageMinShrinkFactor: z.number().min(1 + Number.EPSILON).max(Number.MAX_VALUE).default(DEFAULT_REQUEST_IMAGE_MIN_SHRINK_FACTOR),
    requestImageByteHeadroom: z.number().min(Number.MIN_VALUE).max(1).default(DEFAULT_REQUEST_IMAGE_BYTE_HEADROOM),
    requestImageCacheMaxBytes: z.number().step(1).min(0),
    imageCompressionConcurrency: z.number().step(1).min(1).max(MAX_IMAGE_COMPRESSION_CONCURRENCY)
      .default(DEFAULT_IMAGE_COMPRESSION_CONCURRENCY),
  })

  /** Absolute versioned storage root. */
  readonly root: string
  readonly imageLimits: ImageAttachmentLimits
  /** Resolved provider-independent normalization policy. */
  readonly normalizationPolicy: Readonly<NormalizationPolicy>
  /** Resolved instance-level compression limit. */
  readonly imageCompressionConcurrency: number
  /** Resolved byte cap for the in-memory request-image variant LRU (`0` disables caching). */
  readonly requestImageCacheMaxBytes: number
  private readonly requestImageResizePolicy: Readonly<RequestImageResizePolicy>
  private readonly cacheRoot: string
  private readonly compression: CompressionLimiter
  /** One immutable object is enough to compare a retry, including a renamed upload. */
  private lastFile?: FileAttachmentRef
  private readonly requestInflight = new Map<string, SharedRequest<RequestImageAttachment>>()
  private readonly requestImageCache = new Map<string, RequestImageAttachment>()
  private requestImageCacheBytes = 0
  private disposed = false

  constructor(ctx: Context, config: Config) {
    super(ctx)
    const dshHome = resolveDshHome(config.dshHome)
    this.root = join(dshHome, 'attachments', 'v1')
    this.cacheRoot = dshCachePath({ dshHome }, 'attachments')
    this.imageLimits = Object.freeze({
      maxImageBytes: config.maxImageBytes ?? DEFAULT_MAX_IMAGE_BYTES,
      maxImagesPerMessage: config.maxImagesPerMessage ?? DEFAULT_MAX_IMAGES_PER_MESSAGE,
      maxMessageImageBytes: config.maxMessageImageBytes ?? DEFAULT_MAX_MESSAGE_IMAGE_BYTES,
      maxImagePixels: config.maxImagePixels ?? DEFAULT_MAX_IMAGE_PIXELS,
      maxImageDimension: config.maxImageDimension ?? DEFAULT_MAX_IMAGE_DIMENSION,
      mediaTypes: Object.freeze(['image/png', 'image/jpeg', 'image/webp', 'image/gif'] as const),
    })
    this.normalizationPolicy = Object.freeze({
      maxPixels: config.normalizedImageMaxPixels ?? DEFAULT_NORMALIZED_IMAGE_MAX_PIXELS,
      maxDimension: config.normalizedImageMaxDimension ?? DEFAULT_NORMALIZED_IMAGE_MAX_DIMENSION,
      maxBytes: config.normalizedImageMaxBytes ?? DEFAULT_NORMALIZED_IMAGE_MAX_BYTES,
    })
    const minShrinkFactor = config.requestImageMinShrinkFactor ?? DEFAULT_REQUEST_IMAGE_MIN_SHRINK_FACTOR
    const byteHeadroom = config.requestImageByteHeadroom ?? DEFAULT_REQUEST_IMAGE_BYTE_HEADROOM
    if (!Number.isFinite(minShrinkFactor) || minShrinkFactor <= 1) {
      throw new Error('attachment-local: requestImageMinShrinkFactor must be a finite number greater than one')
    }
    if (!Number.isFinite(byteHeadroom) || byteHeadroom <= 0 || byteHeadroom > 1) {
      throw new Error('attachment-local: requestImageByteHeadroom must be a finite number in (0, 1]')
    }
    this.requestImageResizePolicy = Object.freeze({ minShrinkFactor, byteHeadroom })
    const compressionConcurrency = config.imageCompressionConcurrency ?? DEFAULT_IMAGE_COMPRESSION_CONCURRENCY
    if (!Number.isSafeInteger(compressionConcurrency)
      || compressionConcurrency < 1
      || compressionConcurrency > MAX_IMAGE_COMPRESSION_CONCURRENCY) {
      throw new Error(
        `attachment-local: imageCompressionConcurrency must be an integer from 1 through ${MAX_IMAGE_COMPRESSION_CONCURRENCY}`,
      )
    }
    this.imageCompressionConcurrency = compressionConcurrency
    const requestImageCacheMaxBytes = config.requestImageCacheMaxBytes ?? resolveRequestImageCacheMaxBytes()
    if (!Number.isSafeInteger(requestImageCacheMaxBytes) || requestImageCacheMaxBytes < 0) {
      throw new Error('attachment-local: requestImageCacheMaxBytes must be a non-negative safe integer')
    }
    this.requestImageCacheMaxBytes = requestImageCacheMaxBytes
    this.compression = new CompressionLimiter(compressionConcurrency)
    ctx.effect(() => () => {
      this.disposed = true
      this.requestImageCache.clear()
      this.requestImageCacheBytes = 0
    }, 'attachment-local.request-image-cache')
  }

  async validateImage(input: SaveImageAttachment): Promise<void> {
    await this.compression.run(() => validateImageFile(input, this.imageLimits, this.normalizationPolicy))
  }

  override async saveImages(inputs: readonly SaveImageAttachment[]): Promise<readonly ImageAttachmentRef[]> {
    this.validateImageBatch(inputs)
    const prepared = await Promise.all(inputs.map(input => this.compression.run(
      () => prepareImageFile(input, this.imageLimits, this.normalizationPolicy),
    )))
    const refs: ImageAttachmentRef[] = []
    for (const image of prepared) {
      const ref = await commitPreparedImageFile(this.root, image)
      this.invalidateCachedAttachment(ref.attachmentId)
      refs.push(ref)
    }
    return refs
  }

  async saveImage(input: SaveImageAttachment): Promise<ImageAttachmentRef> {
    const prepared = await this.compression.run(
      () => prepareImageFile(input, this.imageLimits, this.normalizationPolicy),
    )
    const ref = await commitPreparedImageFile(this.root, prepared)
    this.invalidateCachedAttachment(ref.attachmentId)
    return ref
  }

  async readImage(ref: ImageAttachmentRef, signal?: AbortSignal): Promise<StoredImageAttachment> {
    return readImageFile(this.root, ref, signal)
  }

  override imageHostPath(ref: ImageAttachmentRef): string {
    return normalizedImagePath(this.root, ref)
  }

  override async saveFile(input: SaveFileAttachment): Promise<FileAttachmentRef> {
    const ref = await saveFileVerbatim(this.root, input)
    this.lastFile = { ...ref }
    return ref
  }

  override async saveFileStream(input: SaveFileStreamAttachment): Promise<FileAttachmentRef> {
    const ref = await saveFileStreamVerbatim(this.root, input, this.lastFile)
    this.lastFile = { ...ref }
    return ref
  }

  override readFileStream(ref: FileAttachmentRef, signal?: AbortSignal): AsyncIterable<Uint8Array> {
    return readFileStreamVerbatim(this.root, ref, signal)
  }

  override fileHostPath(ref: FileAttachmentRef): string {
    return storedFilePath(this.root, ref)
  }

  override async readImageRequest(
    ref: ImageAttachmentRef,
    target: ImageRequestTarget,
    signal?: AbortSignal,
  ): Promise<RequestImageAttachment> {
    return this.requestVersion(ref, target, undefined, signal)
  }

  private requestVersion(
    ref: ImageAttachmentRef,
    target: ImageRequestTarget,
    stored: StoredImageAttachment | undefined,
    signal: AbortSignal | undefined,
  ): Promise<RequestImageAttachment> {
    signal?.throwIfAborted()
    const variantId = requestImageVariantId(ref, target, this.requestImageResizePolicy)
    const key = String(variantId)
    const cacheKey = requestImageMemoryCacheKey(key, ref)
    const cached = this.readCachedRequestImage(cacheKey, ref)
    if (cached !== undefined) return Promise.resolve(cached)
    let operation = this.requestInflight.get(key)
    if (operation?.controller.signal.aborted) {
      this.requestInflight.delete(key)
      operation = undefined
    }
    if (operation === undefined) {
      const shared = new SharedRequest<RequestImageAttachment>(sharedSignal => this.compression.run(async () => {
        const request = await readRequestImageFile(
          this.cacheRoot,
          stored ?? await this.readImage(ref, sharedSignal),
          target,
          this.requestImageResizePolicy,
          sharedSignal,
        )
        this.storeCachedRequestImage(cacheKey, request)
        return request
      }))
      operation = shared
      this.requestInflight.set(key, shared)
      void shared.promise.finally(() => {
        if (this.requestInflight.get(key) === shared) this.requestInflight.delete(key)
      }).catch(() => {})
    }
    return operation.wait(signal)
  }

  private readCachedRequestImage(cacheKey: string, ref: ImageAttachmentRef): RequestImageAttachment | undefined {
    if (this.requestImageCacheMaxBytes === 0) return undefined
    const entry = this.requestImageCache.get(cacheKey)
    if (entry === undefined) return undefined
    this.requestImageCache.delete(cacheKey)
    this.requestImageCache.set(cacheKey, entry)
    return entry.attachment === ref ? entry : { ...entry, attachment: ref }
  }

  private storeCachedRequestImage(cacheKey: string, value: RequestImageAttachment): void {
    if (this.disposed || this.requestImageCacheMaxBytes === 0) return
    if (value.bytes > this.requestImageCacheMaxBytes) return
    const existing = this.requestImageCache.get(cacheKey)
    if (existing !== undefined) {
      this.requestImageCache.delete(cacheKey)
      this.requestImageCacheBytes -= existing.bytes
    }
    while (this.requestImageCacheBytes + value.bytes > this.requestImageCacheMaxBytes && this.requestImageCache.size > 0) {
      const oldestKey = this.requestImageCache.keys().next().value
      /* v8 ignore next -- Map size is positive above, so the first iterator entry exists. */
      if (oldestKey === undefined) break
      const oldest = this.requestImageCache.get(oldestKey)
      this.requestImageCache.delete(oldestKey)
      /* v8 ignore else -- every key yielded from this Map resolves to its stored entry. */
      if (oldest !== undefined) this.requestImageCacheBytes -= oldest.bytes
    }
    this.requestImageCache.set(cacheKey, value)
    this.requestImageCacheBytes += value.bytes
  }

  private invalidateCachedAttachment(attachmentId: ImageAttachmentRef['attachmentId']): void {
    for (const [key, entry] of this.requestImageCache) {
      if (entry.attachment.attachmentId !== attachmentId) continue
      this.requestImageCache.delete(key)
      this.requestImageCacheBytes -= entry.bytes
    }
  }

}

export default LocalAttachmentStore
