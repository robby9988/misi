/** Compare explicit WinUI RPC call sites with built Typert descriptors. */
import { readdirSync, readFileSync } from 'node:fs'
import { join, relative, resolve } from 'node:path'
import { collectEndpoints, endpointId, findRemoteArtifacts } from './catalog.mjs'

const root = resolve(import.meta.dirname, '../../../..')
const source = join(root, 'apps/desktop-winui/src')
const endpoints = collectEndpoints(await findRemoteArtifacts(root))
const methods = new Map(endpoints.map(method => [endpointId(method.endpoint), method]))
const calls = new Map()
const errors = []
const unresolved = []

const names = new Set(endpoints.map(method => method.endpoint))

function inspect(file, app) {
  const code = readFileSync(file, 'utf8')
  const locationAt = index => relative(root, file).replaceAll('\\', '/') + ':' + code.slice(0, index).split('\n').length
  if (app) {
    for (const match of code.matchAll(/\b(?:CallRawAsync|CallAsync|OpenStream(?:Async)?|RemoteEndpoint)\b|"([\w$/]+)"/g)) {
      if (match[1] && !names.has(match[1]) && !['$events', '$events/result'].includes(match[1])) continue
      errors.push({ location: locationAt(match.index), directAppRpc: match[0] })
    }
    return
  }

  function record(field, mode, location) {
    const method = methods.get(field)
    const endpoint = method?.endpoint ?? field
    if (!method || method.mode !== mode) {
      errors.push({ endpoint, location, mode, expected: method?.mode ?? 'unknown' })
    }
    if (!calls.has(endpoint)) calls.set(endpoint, [])
    calls.get(endpoint).push(location)
  }

  // Count typed unary wrappers at the caller that chooses the method.
  const parameters = new Set(Array.from(code.matchAll(/\(RemoteEndpoint\s+(\w+),/g), match => match[1]))
  const pattern = /\b(CallRawAsync|CallAsync|OpenStreamAsync|WriteAsync|Read)(?:<[^()]+>)?\s*\(\s*([^,()]+)\s*,/g
  for (const match of code.matchAll(pattern)) {
    const [, action, argument] = match
    const variable = argument.trim()
    const location = locationAt(match.index)
    if (variable.startsWith('RemoteEndpoint.')) {
      if (variable === 'RemoteEndpoint.Events' || variable === 'RemoteEndpoint.EventResult') continue
      record(variable.slice('RemoteEndpoint.'.length), action === 'OpenStreamAsync' ? 'stream' : 'unary', location)
    } else if (!parameters.has(variable) && action !== 'Read' && action !== 'WriteAsync' && !variable.startsWith('RemoteEndpoint ')) {
      unresolved.push({ location, variable })
    }
  }

  // Binary downloads build their own HTTP envelope.
  for (const match of code.matchAll(/RemoteEndpoint\.(\w+\.\w+)\.RequireMode\(ParityMethodMode\.(Unary|Stream)\)/g)) {
    record(match[1], match[2].toLowerCase(), locationAt(match.index))
  }
}

function scan(directory, app) {
  for (const entry of readdirSync(directory, { withFileTypes: true })) {
    if (entry.name === 'bin' || entry.name === 'obj') continue
    const file = join(directory, entry.name)
    if (entry.isDirectory()) scan(file, app)
    else if (entry.isFile() && file.endsWith('.cs') && (app || !file.endsWith('.g.cs'))) inspect(file, app)
  }
}

scan(join(source, 'Misi.Native.App'), true)
scan(join(source, 'Misi.Native.Core'), false)
const rows = endpoints.map(({ endpoint, mode, package: owner }) => ({
  endpoint, mode, owner, callSites: calls.get(endpoint) ?? [],
}))
const direct = rows.filter(row => row.callSites.length > 0).length
console.log(JSON.stringify({ declared: rows.length, direct, unresolved, errors, rows }, null, 2))
if (errors.length || unresolved.length || !direct) process.exitCode = 1
