/**
 * Shared loader for the WinUI parity tools: walks the workspace `packages/`
 * tree for generated Typert Remote artifacts (`lib/typert.remote-client.js`)
 * and imports each as the authoritative wire descriptor of one package.
 *
 * Only generated artifacts are read; nothing here inspects TypeScript source,
 * so an unrebuilt package surfaces as stale/missing data, never as source guess.
 */
import { globSync } from 'node:fs'
import { join } from 'node:path'
import { pathToFileURL } from 'node:url'

/** Locate every generated Remote artifact keyed by its declaring package. */
export async function findRemoteArtifacts(workspaceRoot) {
  const files = globSync('packages/*/*/lib/typert.remote-client.js', { cwd: workspaceRoot })
  const artifacts = []
  for (const relative of files) {
    const file = join(workspaceRoot, relative)
    const packageDir = file.slice(0, -'/lib/typert.remote-client.js'.length)
    const mod = await import(pathToFileURL(file).href)
    const info = mod.TYPERT_REMOTE ?? mod.default
    if (!info?.package || !info.methods) throw new Error(`Invalid Remote descriptor: ${file}`)
    artifacts.push({
      package: info.package,
      packageDir: packageDir.replaceAll('\\', '/'),
      artifactPath: file.replaceAll('\\', '/'),
      methods: info.methods,
    })
  }
  artifacts.sort((a, b) => a.package.localeCompare(b.package))
  return artifacts
}

/** Flatten artifacts into one sorted endpoint list with method descriptors. */
export function collectEndpoints(artifacts) {
  const endpoints = []
  for (const artifact of artifacts) {
    for (const [endpoint, method] of Object.entries(artifact.methods)) {
      endpoints.push({
        endpoint,
        package: artifact.package,
        packageDir: artifact.packageDir,
        artifactPath: artifact.artifactPath,
        mode: method.mode ?? 'unary',
        invocation: method.invocation ?? { kind: 'direct' },
        scope: method.scope ?? null,
        parameters: method.parameters ?? [],
        description: method.description ?? '',
      })
    }
  }
  endpoints.sort((a, b) => a.endpoint.localeCompare(b.endpoint))
  if (!endpoints.length) throw new Error('Build the Typert Remote artifacts before generating the catalog')
  const names = new Set()
  for (const { endpoint } of endpoints) {
    if (names.has(endpoint)) throw new Error(`Duplicate Remote endpoint: ${endpoint}`)
    names.add(endpoint)
  }
  return endpoints
}

/** C# nested type and field for one Typert service/method pair. */
export function endpointId(endpoint) {
  if (!/^[a-zA-Z]\w*\/[a-zA-Z]\w*$/.test(endpoint)) throw new Error('Invalid Remote name: ' + endpoint)
  return endpoint.split('/').map(part => part[0].toUpperCase() + part.slice(1)).join('.')
}
