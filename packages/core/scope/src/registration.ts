/** Host-local identities for contributions owned by Cordis effects. @module */
import type { Context } from '@deepseek-ai/cordis'
import { brandNumber } from '@deepseek-ai/dsh-brand'
import type { BrandedNumber } from '@deepseek-ai/dsh-brand'
import { scopeOf } from './index.ts'

const identities = new WeakMap<object, number>()
let nextIdentity = 0

function identity(key: object): number {
  let id = identities.get(key)
  if (id === undefined) {
    id = ++nextIdentity
    identities.set(key, id)
  }
  return id
}

/** Host-local observation identities ordered with registration instances. */
export interface ObservationContext {
  readonly viewerId: BrandedNumber<'ContributionScope'> | null
  readonly stepId: BrandedNumber<'ContributionStep'> | null
}

/**
 * Identify the viewer and step independently of each contributing scope.
 * @param viewer - exact scope or the global view.
 * @param step - captured step when available.
 * @returns host-local identities shared with registration observations.
 */
export function observationContext(viewer?: object, step?: object): ObservationContext {
  return {
    viewerId: viewer ? brandNumber<BrandedNumber<'ContributionScope'>>(identity(viewer)) : null,
    stepId: step ? brandNumber<BrandedNumber<'ContributionStep'>>(identity(step)) : null,
  }
}

/** Current position on the viewer's scope chain and the lifetime of the underlying installation. */
export interface ScopedRegistration {
  readonly registration: ContributionRegistration
  readonly placement: 'global' | 'ancestor' | 'local'
}

/** Read-only lifetime shared by successive observations of one installation. */
export interface ContributionRegistration {
  /** New for every installation, including re-registering the same object. */
  readonly instanceId: BrandedNumber<'ContributionInstance'>
  /** Identity of the owning registry within this host. */
  readonly registryId: BrandedNumber<'ContributionRegistry'>
  /** Cordis Fiber owning the effect. */
  readonly fiberId: BrandedNumber<'ContributionFiber'>
  /** Originating context tag. Service-wide registries may publish beyond this scope. */
  readonly scopeId: BrandedNumber<'ContributionScope'> | null
  /** Live even when retained after removal from the registry. */
  readonly state: 'active' | 'disposed'
}

/**
 * Record one successful insertion. The registry calls release in its existing undo before notifying readers.
 * @param ctx - effect owner.
 * @param registry - stable storage identity shared by service proxies.
 * @returns a public observation and its owner-only release function.
 */
export function beginRegistration(ctx: Context, registry: object): {
  registration: ContributionRegistration
  release: () => void
} {
  const scope = scopeOf(ctx)
  let active = true
  const registration: ContributionRegistration = Object.freeze({
    instanceId: brandNumber<BrandedNumber<'ContributionInstance'>>(++nextIdentity),
    registryId: brandNumber<BrandedNumber<'ContributionRegistry'>>(identity(registry)),
    fiberId: brandNumber<BrandedNumber<'ContributionFiber'>>(identity(ctx.fiber)),
    scopeId: scope === undefined ? null : brandNumber<BrandedNumber<'ContributionScope'>>(identity(scope)),
    get state(): 'active' | 'disposed' { return active ? 'active' : 'disposed' },
  })
  return { registration, release: () => { active = false } }
}
