/** Transient, inert content for a preparing render_ui call. */
import { useId } from 'react'
import type { PropsLocale, PropsRuntime } from '@deepseek-ai/dsh-client-ui-slots/client'
import type {} from '@deepseek-ai/dsh-client-ui-tool/client'
import { DEFAULT_A2UI_LIMITS, DEFAULT_MAX_SURFACE_BYTES, validateBuiltinProps } from '@deepseek-ai/dsh-util-a2ui-protocol'
import { PreviewErrorBoundary } from './A2UIFenceLayer.tsx'
import { compilePreviewSurface } from './fence.ts'
import { A2UIComponentNode } from './renderer/ComponentRenderer.tsx'
import css from './renderer/A2UISurfaceView.module.css'

type Props = PropsRuntime<'tool.call.preview'> & PropsLocale<'a2ui'>

function ignoreEdit(): void { /* Preview content has no backing Session surface. */ }

/**
 * Draw completed components until the Tool owner dispatches or removes this call.
 * @param props - Preparing call and A2UI dictionary.
 * @returns A read-only subtree or null before usable content arrives.
 */
export function A2UIStreamPreview({ block, t }: Props) {
  const localId = useId()
  const { args } = block
  const tree = args.recordPrefix('tree', DEFAULT_MAX_SURFACE_BYTES, true)
  const components = args.recordPrefix('components', DEFAULT_MAX_SURFACE_BYTES, true)
  const root = args.text('root')
  const catalogId = args.text('catalogId')
  const dataModel = args.recordPrefix('dataModel', DEFAULT_A2UI_LIMITS.maxDataBytes, true)
  if (args.invalid || args.isSealed || (tree === undefined && components === undefined)) return null
  if (args.has('catalogId') && !args.complete('catalogId')) return null
  const id = 'preview-' + localId.replace(/[^a-zA-Z0-9]/gu, '').slice(0, 48)
  const surface = compilePreviewSurface({ tree, components, root, catalogId, dataModel }, t, id)
  if (!surface || surface.components.some(node => node.type === 'Modal'
    || validateBuiltinProps(node.type, node.props ?? {}, 'props'))) return null
  return (
    <PreviewErrorBoundary key={block.callId} fallback={null}>
      <div className={css.root} data-a2ui-preview="" inert>
        <div className={css.body}>
          <A2UIComponentNode id={surface.root} ctx={{
            surfaceId: surface.surfaceId,
            byId: new Map(surface.components.map(node => [node.id, node])),
            dataModel: surface.dataModel,
            scopePrefix: undefined,
            disabled: true,
            surfaceBlocked: true,
            blocked: true,
            patches: [],
            activeTabs: {},
            tableViews: {},
            t,
            onPatches: ignoreEdit,
            onDispatch: ignoreEdit,
            onActiveTab: ignoreEdit,
            onTableView: ignoreEdit,
          }} />
        </div>
      </div>
    </PreviewErrorBoundary>
  )
}
