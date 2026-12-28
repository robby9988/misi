# A2UI

English | [中文](a2ui.zh.md)

A2UI is the declarative interactive-surface subsystem. The [surface seam](../../packages/interaction/a2ui) (`ctx.a2ui`) registers component catalogs, records durable surfaces, and exposes them through the `a2uiSurfaces` Session projection; the [model-facing tools](../../packages/interaction/tool-a2ui) (`render_ui` and `update_ui`) create and change surfaces; the [protocol library](../../packages/util/a2ui-protocol) compiles surfaces and evaluates expressions; and the [browser client](../../packages/client/ui-a2ui) renders the inline Chat card, the Right Workbench tab, and the Markdown `a2ui` fence preview. The built-in catalog `dsh.a2ui.v1` renders 29 component types shared by every presentation.

Source: [`packages/interaction/a2ui/src/types.ts`](../../packages/interaction/a2ui/src/types.ts)

## Durable events and projection

Surfaces live in the Session log through three log-only `SessionEventMap` events; none is a surface event, so surface content reaches the model only through later actions or tool results. Readers that do not know a catalog preserve these payloads without interpreting them.

| Event | Payload | Meaning |
|---|---|---|
| `a2ui/create` | `A2UISurfaceCreateEvent` | Renders one new surface; `waitForAction: true` starts its projected status as `awaiting_action`. |
| `a2ui/update` | `A2UISurfaceUpdateEvent` | Writes one partial change — components, title, placement, root, data-model patches or replacement, and an optional recorded action. The payload is the change, never the resulting surface, so replay re-applies it in order. |
| `a2ui/delete` | `A2UISurfaceDeleteEvent` | Closes one surface. A closed surface stays readable and never accepts an action again. |

```ts type-equiv
/** Lifecycle of one rendered surface: live, waiting for a user action, or closed. */
type A2UISurfaceStatus = 'active' | 'awaiting_action' | 'closed'
```

```ts type-equiv
/** One user action a surface dispatched into its Session. */
interface A2UIActionRecord {
  /** Declared action name the model reads back. */
  readonly actionName: string
  /** Component whose action the user triggered. */
  readonly sourceComponentId: string
  /** Evaluated context the renderer dispatched with the action. */
  readonly context: Readonly<Record<string, JsonValue>>
  /** Host-clock time the action was recorded. */
  readonly time: number
}
```

```ts type-equiv
/** One surface as every Client reads it. */
interface A2UIProjectedSurface {
  /** Session-unique surface id. */
  readonly surfaceId: A2UISurfaceId
  /** Catalog the component types were compiled against. */
  readonly catalogId: string
  /** Human-facing surface title. */
  readonly title: string
  /** Where the surface renders. */
  readonly placement: A2UIPlacement
  /** Id of the root component. */
  readonly root: A2UIComponentId
  /** Every component of the surface. */
  readonly components: readonly A2UIFlatComponent[]
  /** Reactive data model every JSON Pointer binding reads. */
  readonly dataModel: Readonly<Record<string, JsonValue>>
  /** Lifecycle status of the surface. */
  readonly status: A2UISurfaceStatus
  /** Turn the surface was last written in. */
  readonly turn: number
  /** Step the surface was last written in. */
  readonly step: number
  /** Tool call that rendered the surface. */
  readonly callId?: ToolCallId
  /** Number of committed writes to this surface. */
  readonly revision: number
  /** Most recent user action the surface dispatched. */
  readonly lastAction?: A2UIActionRecord
}
```

```ts type-equiv
/** Every surface of one Session, in creation order. */
interface A2UISurfaceProjectionView {
  /** Surfaces the Session still retains. */
  readonly surfaces: readonly A2UIProjectedSurface[]
}
```

```ts type-equiv
/** Payload of the `a2ui/create` event. */
interface A2UISurfaceCreateEvent {
  /** Session-unique surface id. */
  readonly surfaceId: A2UISurfaceId
  /** Turn that rendered the surface. */
  readonly turn: number
  /** Step that rendered the surface. */
  readonly step: number
  /** Tool call that rendered the surface. */
  readonly callId?: ToolCallId
  /** Catalog the component types were compiled against. */
  readonly catalogId: string
  /** Human-facing surface title. */
  readonly title: string
  /** Where the surface renders. */
  readonly placement: A2UIPlacement
  /** Id of the root component. */
  readonly root: A2UIComponentId
  /** Every component of the surface. */
  readonly components: readonly A2UIFlatComponent[]
  /** Reactive data model every JSON Pointer binding reads. */
  readonly dataModel: Readonly<Record<string, JsonValue>>
  /** Whether a foreground wait is waiting for an action on this surface. */
  readonly waitForAction?: boolean
}
```

```ts type-equiv
/** Payload of the `a2ui/update` event. */
interface A2UISurfaceUpdateEvent {
  /** Surface the update applies to. */
  readonly surfaceId: A2UISurfaceId
  /** Turn that wrote the update. */
  readonly turn: number
  /** Step that wrote the update. */
  readonly step: number
  /** Tool call that wrote the update. */
  readonly callId?: ToolCallId
  /** Replacement title. */
  readonly title?: string
  /** Replacement placement. */
  readonly placement?: A2UIPlacement
  /** Replacement root id. */
  readonly root?: A2UIComponentId
  /** Components upserted by id, or the whole replacement list with `replaceComponents`. */
  readonly components?: readonly A2UIFlatComponent[]
  /** Whether `components` replaces the whole list. */
  readonly replaceComponents?: boolean
  /** Pointer patches applied to the data model. */
  readonly dataPatches?: readonly A2UIDataPatch[]
  /** Replacement data model. */
  readonly replaceDataModel?: Readonly<Record<string, JsonValue>>
  /** Most recent user action recorded alongside this update (for foreground waits). */
  readonly lastAction?: A2UIActionRecord
}
```

```ts type-equiv
/** Payload of the `a2ui/delete` event. */
interface A2UISurfaceDeleteEvent {
  /** Surface being closed. */
  readonly surfaceId: A2UISurfaceId
  /** Turn that closed the surface. */
  readonly turn: number
  /** Step that closed the surface. */
  readonly step: number
  /** Tool call that closed the surface. */
  readonly callId?: ToolCallId
  /** Why the surface closed. */
  readonly reason?: string
}
```

`a2uiSurfaceProjectionDefinition` registers with `ctx.sessionProjections` under the `a2uiSurfaces` key and folds the `a2ui/*` events, steered `a2ui-action` user messages, and the durable results of tool calls that rendered waiting surfaces. A position-only change reuses the same surface view, so no Client publication occurs. `a2ui/update` preserves the surface status and increments `revision`; `a2ui/delete` closes it and keeps it readable. A steered action message records its parsed context as `lastAction` and returns an `awaiting_action` surface to `active`; the result of a waiting call releases it the same way. The projection retains at most 64 surfaces (`MAX_A2UI_PROJECTED_SURFACES`), dropping oldest closed surfaces first and then oldest remaining ones.

## The surface service

`ctx.a2ui` is `A2UIService` from [dsh-a2ui](../../packages/interaction/a2ui). It seeds the built-in catalog `dsh.a2ui.v1`, exposes catalog reads (`registerCatalog`, `getCatalog`, `listCatalogs`) and surface reads (`listSurfaces`, `getSurface`), and records surface writes (`createSurface`, `updateSurface`, `deleteSurface`). Writes require the exact live root agent in an open model turn and a registered surface projection; violations raise `A2UIError` with codes such as `CALLER_NOT_LIVE`, `DELEGATED_CALLER`, `TURN_REQUIRED`, `PROJECTION_UNAVAILABLE`, `INVALID_SURFACE`, `SURFACE_LIMIT`, `SURFACE_NOT_FOUND`, `SURFACE_CLOSED`, `DUPLICATE_CATALOG`, `INVALID_ACTION`, and `INVALID_PATCHES`. A context without `ctx.sessionProjections` still reads catalogs, while a write fails as `PROJECTION_UNAVAILABLE`.

| Field | Default | Meaning |
|---|---|---|
| `maxComponents` | `200` | Maximum component nodes one surface may hold |
| `maxDepth` | `16` | Maximum nesting depth of one surface's component graph |
| `maxDataBytes` | `131072` | Maximum serialized byte size of one surface's data model |
| `maxExpressionDepth` | `12` | Maximum call nesting of one expression |
| `maxSurfacesPerSession` | `64` | Maximum retained active surfaces before `SURFACE_LIMIT` |
| `defaultWaitTimeoutSeconds` | `120` | Default foreground wait for a surface action, in seconds |

`awaitAction(agent, surfaceId, { timeoutMs?, signal })` holds a foreground wait until a Client dispatches a matching action, the surface closes, or the wait times out or is aborted. It returns `{ status: 'resolved', action }` or `{ status: 'pending' }`; the timeout defaults to `defaultWaitTimeoutSeconds`. A timeout leaves the surface active so a later action still steers into the agent. Creating a surface (including one that replaces an existing id) or closing it settles an existing wait as pending, and disposing the service settles every wait as pending.

`dispatchAction(agent, input)` is the `@Remote` path a Client uses. It rejects a surface that is missing or closed with `{ accepted: false, reason: 'not_found' | 'closed' }`, requires the named event action to be declared on the source component (`INVALID_ACTION`), bounds the action context by `maxDataBytes`, and validates any `dataPatches` before committing them. Edits commit first as an `a2ui/update` event, so the agent reads the state the user saw. A live wait on the surface then receives the action, records `lastAction` on the update, and resolves with delivery `resolved_wait`; otherwise the action steers into the running turn as a user message whose source is `a2ui-action` and whose compact JSON text carries `kind: 'a2ui_user_action'`, surface and action identity, the evaluated context, optional patches, and either declared `includePaths` values, the full `dataModel` when it fits within 4,096 bytes, or `dataModelTruncated` with `dataModelKeys`.

## Browser presentations

[dsh-client-ui-a2ui](../../packages/client/ui-a2ui) registers the `a2ui` locale dictionaries, the `a2ui-surface` Conversation Node and its keyed `conversation.chat.node` renderer, the Right Workbench tab type, the Markdown fence layer, and the General settings row. Every presentation of one surface inside one Session reads one declared store entry keyed by Session and surface id, so uncommitted data-model edits, the docked location, the Simple override, the selected component tab, and a table's sort and filter agree across the Chat card, the Workbench tab, the floating panel, and a fence preview.

The Chat card draws the surface inline where the agent created it. Its header pops the surface out into the Right Workbench (`destination: 'sidebar'`) or a floating panel (`destination: 'float'`) through `ctx.sidebarRight.openContent('a2ui', { surfaceId, title }, { key: String(surfaceId), destination })`, and the card then stands in with a compact strip that returns it to the chat. The docked tab draws the same surface and returns it to the chat from its own header or when its tab closes. The tab type registers with `ctx.sidebarRightTabs` under id `@deepseek-ai/dsh-client-ui-a2ui`, kind `a2ui`, `multiple: true`, and `priority: 'builtin'`; its navigation parameters are `{ surfaceId, title? }`, and its body and chip title fill the keyed `sidebar.right.pane.tab` and `sidebar.right.pane.tab.title` seats.

The General settings row `a2ui-presentation` (order 40 in `settings.general.group.display.item`) switches every surface between the `standard` interactive card and a `simple` compact summary of the data model's scalar members. The preference is the `presentationMode` field of the `ui-a2ui` Host settings namespace, defaulting to `standard`; a change publishes locally at once and queues its Host write, and a per-surface override can return to the shared preference. An `event` action dispatches together with the user's uncommitted edits; a refused dispatch keeps those edits and shows a dismissible localized notice, and a closed surface draws read-only.

A settled Markdown fence whose info string is `a2ui` renders a live preview through the `conversation.chat.markdown.fence` layer keyed `a2ui`. The fence body is JSON that names either a nested `tree` or a flat `root` plus `components`, optionally with `surfaceId`, `title`, `placement`, `catalogId`, and `dataModel`; it compiles against the default catalog and limits. While the document streams, or when the body is not valid JSON or not a valid surface, or when its renderer throws, the fence stays the original code block. A fence gets a per-instance surface id derived from `fence-preview` and its React instance id, shares the local store state, renders no pop-out control, and answers an event action with a localized notice instead of dispatching into a Session. The 29 component types in the built-in catalog cover layouts, display widgets, tables and charts, code and diff views, and interactive inputs; every component resolves dynamic values against the same data model and writes edits through the shared store.

## Model-facing tools

[dsh-tool-a2ui](../../packages/interaction/tool-a2ui) registers `render_ui`, `update_ui` and `describe_ui`. The prompt section at order 2950 lists built-in properties. `describe_ui` returns examples by component name. The Web `adaptive`, `standard`, `ptc` and `cordis` presets mount the plugin.

`render_ui` takes `surfaceId` and `title`, optional `placement` (defaulting to `defaultPlacement`), `catalogId`, either a nested `tree` or a flat `root` plus `components`, `dataModel`, `waitForAction`, and `timeoutSeconds`. It structurally reads the model-submitted tree or components, passes the surface to `ctx.a2ui.createSurface` with the tool call id, and turns a rejected surface into a `ToolArgsError` the model can correct. Without `waitForAction` it returns `{ status: 'rendered', surfaceId, placement, componentCount }`; with it, `timeoutSeconds` must be an integer from 1 through `maxWaitTimeoutSeconds` (default 300), and the result is `pending`, or `action` carrying the dispatched action fields. `update_ui` applies a partial change to a retained surface and can close it; closing cannot be combined with other changes. `defaultPlacement` defaults to `inline`.

<!-- BEGIN GENERATED cordis-surface (gen-cordis-catalog.ts) — do not edit between markers -->

<a id="cordis-surface"></a>

## Cordis API

Generated from source by `scripts/gen-cordis-catalog.ts` (verified fresh by `pnpm run verify-cordis-catalog` in doc-sync; regenerate with `pnpm run gen-cordis-catalog`) — the language sides differ only in locale-specific paired document paths. Signature blocks use a `ts cordis-catalog` fence and keep the original source JSDoc; dispatch modes are defined in the [primer](../cordis-primer.md#dispatch-modes), and the framework-inherited `ctx` API lives in [cordis-api/inherited.md](../cordis-api/inherited.md).

<a id="ctxa2ui--a2uiservice"></a>

### `ctx.a2ui` — `A2UIService`

`ctx.a2ui`: the surface catalog registry, the surface projection, and the surface writes.

```ts cordis-catalog
/**
 * Register one component catalog a surface may be compiled against.
 * @param descriptor - catalog identity and the component types it renders.
 * @returns the disposer that removes the catalog again.
 * @throws {A2UIError} `DUPLICATE_CATALOG` when the id is already registered.
 */
registerCatalog(descriptor: A2UICatalogDescriptor): () => Promise<void>

/**
 * Read one registered catalog.
 * @param id - catalog identity.
 * @returns the registered catalog, or undefined when no catalog holds that id.
 */
getCatalog(id: string): A2UICatalogDescriptor | undefined

/**
 * List every registered catalog.
 * @returns the registered catalogs in registration order.
 */
@Remote listCatalogs(): readonly A2UICatalogDescriptor[]

/**
 * List every surface one Session still retains.
 * @param session - Session whose surfaces are read.
 * @returns the retained surfaces in creation order.
 */
listSurfaces(session: Session): readonly A2UIProjectedSurface[]

/**
 * Read one retained surface.
 * @param session - Session whose surfaces are read.
 * @param surfaceId - surface identity.
 * @returns the surface, or undefined when this Session retains none by that id.
 */
getSurface(session: Session, surfaceId: A2UISurfaceId): A2UIProjectedSurface | undefined

/**
 * Render one new surface in a Session.
 * @param agent - Live root agent owning the Session.
 * @param input - surface as the model submitted it.
 * @param options - tool call and foreground-wait declaration.
 * @returns the compiled surface the Session now records.
 * @throws {A2UIError} `INVALID_SURFACE` with one issue per rejected property,
 *   `SURFACE_LIMIT` when a surface id the Session does not retain would exceed
 *   the configured maximum, `CALLER_NOT_LIVE`, `DELEGATED_CALLER`, or `TURN_REQUIRED`.
 */
createSurface( agent: Agent, input: A2UISurfaceCompileInput, options: { callId?: ToolCallId; waitForAction?: boolean } = {}, ): A2UICompiledSurface

/**
 * Apply one partial change to a rendered surface.
 * @param agent - Live root agent owning the Session.
 * @param surfaceId - surface the change applies to.
 * @param update - partial change.
 * @param options - tool call that wrote the change.
 * @returns the surface as it now stands.
 * @throws {A2UIError} `SURFACE_NOT_FOUND`, `SURFACE_CLOSED`, `INVALID_SURFACE`,
 *   `CALLER_NOT_LIVE`, `DELEGATED_CALLER`, or `TURN_REQUIRED`.
 */
updateSurface( agent: Agent, surfaceId: A2UISurfaceId, update: A2UISurfaceUpdateInput, options: { callId?: ToolCallId } = {}, ): A2UICompiledSurface & { readonly revision: number }

/**
 * Close one rendered surface and release any foreground wait on it.
 * @param agent - Live root agent owning the Session.
 * @param surfaceId - surface being closed.
 * @param options - tool call that closed the surface and the recorded reason.
 * @throws {A2UIError} `SURFACE_NOT_FOUND`, `SURFACE_CLOSED`, `CALLER_NOT_LIVE`,
 *   `DELEGATED_CALLER`, or `TURN_REQUIRED`.
 */
deleteSurface(agent: Agent, surfaceId: A2UISurfaceId, options: { callId?: ToolCallId; reason?: string } = {}): void

/**
 * Wait in the foreground for the user to trigger an action on one surface.
 *
 * A timeout leaves the surface active, so a later click still steers the
 * action into the agent.
 * @param agent - Live root agent owning the Session.
 * @param surfaceId - surface the wait attaches to.
 * @param options - optional timeout and the caller's cancellation signal.
 * @returns the dispatched action, or a pending result when the window closed.
 *   A wait this surface already holds is settled as pending and released first.
 * @throws {A2UIError} `SURFACE_NOT_FOUND`, `SURFACE_CLOSED`, `CALLER_NOT_LIVE`,
 *   or `DELEGATED_CALLER`; the caller's abort reason when the signal aborts.
 */
awaitAction( agent: Agent, surfaceId: A2UISurfaceId, options: { timeoutMs?: number; signal: AbortSignal }, ): Promise<A2UIAwaitActionResult>

/**
 * Dispatch one user action from a rendered surface into the agent.
 *
 * Data-model edits the user made before the action are committed to the
 * Session log first, so the agent reads the state the user saw. A foreground
 * wait on the surface resolves with the action; otherwise the action is
 * steered into the running turn as a user message.
 * @param agent - Live root agent owning the Session.
 * @param input - surface, action, and the edits the user made.
 * @returns how the action was delivered, or why the surface refused it.
 * @throws {A2UIError} `INVALID_PATCHES` when the surface cannot accept the
 *   user's edits or the patched data model exceeds the configured byte bound,
 *   `CALLER_NOT_LIVE`, or `DELEGATED_CALLER`.
 */
@Remote dispatchAction(agent: Agent, input: A2UIDispatchActionInput): A2UIDispatchActionResult
```

Types: [Agent](core.md) · [Session](session.md) · [ToolCallId](core.md)

Source: [`packages/interaction/a2ui/src/index.ts`](../../packages/interaction/a2ui/src/index.ts)
<!-- END GENERATED cordis-surface -->
