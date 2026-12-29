/** Workspace domains and operation-specific annotations for the source catalog. */
import type { Contribution, ContributionFacets } from './contribution-model.ts'

const toolRoles = new Map<string, string>([
  ['job_list', 'discover'], ['job_output', 'collect'], ['job_kill', 'cancel'],
  ['document_render', 'preview'], ['document_convert', 'convert'], ['document_recalculate', 'recalculate'],
  ['memory_read', 'retrieve'], ['memory_search', 'search'], ['memory_write', 'write'], ['memory_delete', 'delete'],
  ['subagent', 'delegate'], ['list_subagent_models', 'discover'],
  ['read_image', 'preview'], ['file_metadata', 'metadata'], ['read', 'retrieve'], ['write', 'write'], ['edit', 'modify'], ['skill', 'load-knowledge'],
])

/**
 * Derive catalog facets from the workspace group, technical kind and known operations.
 * @param item - catalog definition.
 * @param domain - owning workspace group.
 * @returns static roles and potential participation, independent of current permissions or activation.
 */
export function describeContribution(item: Contribution, domain: string): ContributionFacets {
  const { kind, owner, key } = item
  const base: ContributionFacets = { domain, roles: [], flow: [], scope: 'unspecified', phases: [], resources: [] }
  switch (kind) {
    case 'protocol':
      return { ...base, roles: ['protocol', key] }
    case 'tool': {
      const roles = ['execute']
      const role = toolRoles.get(key)
      if (role) roles.push(role)
      const resources: string[] = []
      if (owner === 'tool-document') {
        resources.push('file-read', 'officeKit')
        if (key === 'document_render') resources.push('attachments', 'model.imageInput')
        else resources.push('temporary-file')
      }
      if (owner === 'tool-fs' && ['read', 'read_image', 'file_metadata'].includes(key)) {
        resources.push('file-read')
        if (key === 'read_image') resources.push('attachments', 'model.imageInput')
        if (key === 'file_metadata') resources.push('companion-metadata')
      }
      if (owner === 'tool-memory') resources.push('memory')
      if (owner === 'tool-jobs') resources.push('jobs')
      if (owner === 'tool-workflow') {
        roles.push('orchestrate')
        resources.push('workflowEngine', 'jobs')
        return { domain, roles, flow: ['input', 'output', 'feedback'], scope: 'registration', phases: ['step', 'call', 'background'], resources }
      }
      if (owner === 'mcp-client') roles.push('discover')
      return { domain, roles, flow: ['input', 'output', 'feedback'], scope: 'registration', phases: ['step', 'call'], resources }
    }
    case 'context':
      return { ...base, roles: ['inject', key], flow: ['input'], scope: 'agent', phases: ['step'], resources: ['file-read', 'inbox'] }
    case 'policy':
      return { ...base, roles: ['constrain', key], flow: ['output'], scope: 'registration', phases: ['call'] }
    case 'feedback':
      return { ...base, roles: ['observe', key], flow: ['output', 'feedback', 'input'], scope: 'agent', phases: ['call', 'step'] }
    case 'driver':
      return { ...base, roles: ['drive', key], flow: ['feedback', 'input'], scope: 'agent', phases: ['background', 'step'] }
    case 'skill':
      return { ...base, roles: ['knowledge'], flow: ['input'], scope: 'agent', phases: ['activation', 'step'] }
    case 'model-use':
      return { ...base, roles: ['reason', key], flow: ['inference'], phases: ['call'], resources: ['llm'] }
    case 'projection':
      return { ...base, roles: ['derive-state'], phases: ['mount'] }
    case 'command':
      return { ...base, roles: ['interact'], phases: ['call'] }
    case 'exposure':
      return { ...base, roles: ['delegate'], scope: 'preset', phases: ['mount', 'call'] }
    case 'provider':
      if (key === 'llm') return { ...base, roles: ['inference-provider'], flow: ['inference'], scope: 'service', phases: ['mount', 'call'] }
      return { ...base, roles: ['implement'], phases: ['mount'] }
    case 'service':
      return { ...base, roles: ['interface'] }
    case 'composite':
      return { ...base, roles: ['compose', key] }
    case 'factory':
      return { ...base, roles: ['publish'], phases: ['activation'] }
    case 'package':
      return base
    default:
      return assertNever(kind)
  }
}

function assertNever(kind: never): never {
  throw new Error(`Unclassified contribution kind: ${String(kind)}`)
}
