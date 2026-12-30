/** Installed provider defaults for configuration surfaces. */

import type { Provider } from '@earendil-works/pi-ai'
import type { LlmConfigurableProvider } from '@deepseek-ai/dsh-llm'
import { PROVIDER_DATA } from './provider-data.generated.ts'

/**
 * Return generated display metadata without executing authentication.
 * @param provider - Installed catalog provider, possibly from a newer consumer dependency.
 * @returns Known metadata, or only a fixed public endpoint for an unrecorded provider.
 */
export function providerDefaultsOf(provider: Provider): Pick<LlmConfigurableProvider, 'nativeAuth' | 'defaultBaseURL' | 'baseURLEnv'> {
  const data = PROVIDER_DATA[provider.id]
  // A consumer can install a newer pi-ai within the dependency range. An
  // unrecorded provider remains configurable without guessed auth metadata.
  if (data === undefined) return provider.baseUrl && !provider.baseUrl.includes('{') ? { defaultBaseURL: provider.baseUrl } : {}
  return {
    ...data.defaultBaseURL === undefined ? {} : { defaultBaseURL: data.defaultBaseURL },
    ...data.baseURLEnv === undefined ? {} : { baseURLEnv: data.baseURLEnv },
    nativeAuth: { env: data.env, oauth: provider.auth.oauth !== undefined },
  }
}

/**
 * Every installed chat-capable catalog provider id from the generated metadata snapshot,
 * without loading `@earendil-works/pi-ai/providers/all`.
 * @returns catalog provider ids in catalog order.
 */
export function staticCatalogProviderIds(): readonly string[] {
  return Object.entries(PROVIDER_DATA).flatMap(([id, data]) => data?.servesChat ? [id] : [])
}

/**
 * Return generated display defaults for one catalog provider id without loading `@earendil-works/pi-ai/providers/all`.
 * @param providerId - installed catalog provider id from {@link PROVIDER_DATA}.
 * @returns known endpoint and authentication metadata.
 */
export function staticProviderDefaultsOf(providerId: string): Pick<LlmConfigurableProvider, 'nativeAuth' | 'defaultBaseURL' | 'baseURLEnv'> {
  const data = PROVIDER_DATA[providerId]
  /* v8 ignore next -- callers pass keys enumerated from PROVIDER_DATA. */
  if (data === undefined) return {}
  return {
    ...data.defaultBaseURL === undefined ? {} : { defaultBaseURL: data.defaultBaseURL },
    ...data.baseURLEnv === undefined ? {} : { baseURLEnv: data.baseURLEnv },
    nativeAuth: { env: data.env, oauth: data.oauthLabel !== undefined },
  }
}
