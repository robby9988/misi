/** Link task effects to their actual listener registrations and delivery points. */
import ts from 'typescript'
import type { Contribution, ParticipationKind } from './contribution-model.ts'

type Effect = NonNullable<Contribution['participation']>
interface Description {
  kind: ParticipationKind
  key: string
  surface: Effect['surface']
  delivery: Effect['delivery']
  events: readonly string[]
  description: string
  requires: readonly string[]
  uses?: readonly string[]
}

/** Primary triggers for the participating plugins, including both sides of workspace feedback. */
export const participants: Readonly<Record<string, readonly Description[]>> = {
  'agent-instructions': [
    {
      kind: 'context', key: 'workspace', surface: 'agent', delivery: 'current-step',
      events: ['agent/pre-step'], requires: ['agents', 'workingDirectory', 'fs'],
      description: 'Fold workspace instructions into the entering request after pending refreshes settle',
    },
    {
      kind: 'feedback', key: 'file-touch', surface: 'tools', delivery: 'next-step',
      events: ['tools/result', 'session/event'], requires: ['agents', 'workingDirectory', 'fs'],
      description: 'Refresh instructions after a successful read, write or edit settles with its parent and open step',
    },
  ],
  'tool-call-timeout-policy': [{
    kind: 'policy', key: 'deadline', surface: 'tools', delivery: 'current-call',
    events: ['tools/execute'], requires: ['tools'],
    description: 'Apply the resolved tool deadline when the definition supplies a timeout',
  }],
  'spill-policy': [{
    kind: 'policy', key: 'retention', surface: 'tools', delivery: 'current-call',
    events: ['tools/post-execute', 'tools/ptc-dispatch-log'], requires: ['tools'], uses: ['spillStore'],
    description: 'Bound eligible tool results and program dispatch logs, retaining inline content on spill failure',
  }],
  'repeat-tool-reminder': [{
    kind: 'feedback', key: 'repeat', surface: 'tools', delivery: 'next-step',
    events: ['tools/post-execute', 'agent/pre-step'], requires: [],
    description: 'Return threshold reminders as additional context and reset on user input',
  }],
  'goal-round-driver': [{
    kind: 'driver', key: 'goal-round', surface: 'agent', delivery: 'next-turn',
    events: ['goal/changed', 'agent/status', 'agent/inbox/inserted', 'agent/inbox/claimed', 'agent/inbox/discarded',
      'agent/pre-step', 'session/event', 'agent/error', 'agent/created', 'agent/disposed'],
    requires: ['agents', 'goals', 'sessions'], uses: ['subagents'],
    description: 'Queue a follow-up for an eligible armed goal and check admission before the next round',
  }],
}

/**
 * Check the metadata against literal listener and observation registrations in the owning module.
 * @param owner - package short name.
 * @param file - plugin entry path.
 * @param text - current TypeScript source.
 * @returns verified descriptions indexed by package.
 */
export function checkParticipants(owner: string, file: string, text: string): readonly Description[] {
  const source = ts.createSourceFile(file, text, ts.ScriptTarget.Latest)
  const events = new Set<string>()
  const registered = new Map<string, string>()
  function visit(node: ts.Node): void {
    if (ts.isCallExpression(node)) {
      const [first, id, surface] = node.arguments
      if (node.expression.getText(source) === 'ctx.on' && first && ts.isStringLiteralLike(first)) events.add(first.text)
      if (node.expression.getText(source) === 'registerParticipation') {
        if (!id || !ts.isStringLiteralLike(id) || !surface || !ts.isStringLiteralLike(surface) || registered.has(id.text)) {
          throw new Error(`Expected unique literal participation in ${file}`)
        }
        registered.set(id.text, surface.text)
      }
    }
    ts.forEachChild(node, visit)
  }
  visit(source)
  const descriptions = participants[owner] ?? []
  for (const item of descriptions) {
    const id = `${owner}:${item.kind}:${item.key}`
    if (registered.get(id) !== item.surface) throw new Error(`Missing participation: ${id} in ${file}`)
    registered.delete(id)
    for (const event of item.events) {
      if (!events.has(event)) throw new Error(`Missing listener: ${event} for ${id}`)
    }
  }
  if (registered.size) throw new Error(`Undescribed participation in ${file}: ${[...registered.keys()].join(', ')}`)
  return descriptions
}
