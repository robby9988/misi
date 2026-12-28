# A2UI

[English](a2ui.md) | 中文

A2UI 是声明式交互界面子系统。[界面 seam](../../packages/interaction/a2ui)（`ctx.a2ui`）注册组件目录、记录持久界面，并通过 `a2uiSurfaces` 会话投影暴露这些界面；[面向模型的工具](../../packages/interaction/tool-a2ui)（`render_ui` 与 `update_ui`）创建和修改界面；[协议库](../../packages/util/a2ui-protocol)编译界面并求值表达式；[浏览器客户端](../../packages/client/ui-a2ui)渲染内联对话卡片、右侧 Workbench tab 与 Markdown `a2ui` 围栏预览。内置目录 `dsh.a2ui.v1` 渲染所有呈现共用的 29 种组件类型。

源码：[`packages/interaction/a2ui/src/types.ts`](../../packages/interaction/a2ui/src/types.ts)

## 持久事件与投影

界面通过三种仅写入日志的 `SessionEventMap` 事件留存于会话日志；它们都不是 surface 事件，因此界面内容只能通过后续动作或工具结果到达模型。不认识某个目录的读取方会原样保留这些载荷，而不解释它们。

| 事件 | 载荷 | 作用 |
|---|---|---|
| `a2ui/create` | `A2UISurfaceCreateEvent` | 渲染一个新界面；`waitForAction: true` 让投影状态的初始值为 `awaiting_action`。 |
| `a2ui/update` | `A2UISurfaceUpdateEvent` | 写入一次局部变更——组件、标题、位置、根组件、数据模型补丁或替换，以及可选的已记录动作。载荷是变更本身，而非结果界面，因此回放会按顺序重新应用。 |
| `a2ui/delete` | `A2UISurfaceDeleteEvent` | 关闭一个界面。已关闭的界面保持可读，且不再接受任何动作。 |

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

`a2uiSurfaceProjectionDefinition` 在 `ctx.sessionProjections` 下以 `a2uiSurfaces` 键注册，并折叠 `a2ui/*` 事件、注入的 `a2ui-action` 用户消息，以及渲染等待界面那次工具调用的持久结果。仅位置变化会复用同一界面视图，因此不会产生客户端发布。`a2ui/update` 保留界面状态并递增 `revision`；`a2ui/delete` 关闭界面并保持其可读。注入的动作消息会把解析出的上下文记为 `lastAction`，并把 `awaiting_action` 界面恢复为 `active`；等待调用的结果也以同样方式释放它。投影最多保留 64 个界面（`MAX_A2UI_PROJECTED_SURFACES`），先丢弃最旧的已关闭界面，再丢弃最旧的其余界面。

## 界面服务

`ctx.a2ui` 是 [dsh-a2ui](../../packages/interaction/a2ui) 中的 `A2UIService`。它预置内置目录 `dsh.a2ui.v1`，提供目录读取（`registerCatalog`、`getCatalog`、`listCatalogs`）与界面读取（`listSurfaces`、`getSurface`），并记录界面写入（`createSurface`、`updateSurface`、`deleteSurface`）。写入要求恰好是那个活跃的根 agent，且处于打开的模型轮次并注册了界面投影；违反时抛出带错误码的 `A2UIError`，如 `CALLER_NOT_LIVE`、`DELEGATED_CALLER`、`TURN_REQUIRED`、`PROJECTION_UNAVAILABLE`、`INVALID_SURFACE`、`SURFACE_LIMIT`、`SURFACE_NOT_FOUND`、`SURFACE_CLOSED`、`DUPLICATE_CATALOG`、`INVALID_ACTION` 与 `INVALID_PATCHES`。没有 `ctx.sessionProjections` 的上下文仍可读取目录，但写入会以 `PROJECTION_UNAVAILABLE` 失败。

| 字段 | 默认值 | 含义 |
|---|---|---|
| `maxComponents` | `200` | 单个界面最多可容纳的组件节点数 |
| `maxDepth` | `16` | 单个界面组件图的最大嵌套深度 |
| `maxDataBytes` | `131072` | 单个界面数据模型的最大序列化字节数 |
| `maxExpressionDepth` | `12` | 单个表达式的最大调用嵌套深度 |
| `maxSurfacesPerSession` | `64` | 触发 `SURFACE_LIMIT` 前保留的活跃界面上限 |
| `defaultWaitTimeoutSeconds` | `120` | 界面动作的默认前台等待秒数 |

`awaitAction(agent, surfaceId, { timeoutMs?, signal })` 挂起前台等待，直到客户端分发匹配的动作、界面关闭，或等待超时或被中止。它返回 `{ status: 'resolved', action }` 或 `{ status: 'pending' }`；超时默认取 `defaultWaitTimeoutSeconds`。超时后界面保持活跃，因此之后点击仍会把动作注入 agent。创建界面（包括替换已存在的 id）或关闭界面会把已有等待以 pending 结算；服务释放时会把所有等待以 pending 结算。

`dispatchAction(agent, input)` 是客户端使用的 `@Remote` 路径。对缺失或已关闭的界面返回 `{ accepted: false, reason: 'not_found' | 'closed' }`，要求具名事件动作声明在来源组件上（否则 `INVALID_ACTION`），用 `maxDataBytes` 限制动作上下文，并在提交前校验所有 `dataPatches`。编辑会先作为 `a2ui/update` 事件提交，使 agent 读到用户所见的状态。随后，该界面上的活跃等待收到动作、在更新中记录 `lastAction`，并以 `resolved_wait` 投递结算；否则动作会作为用户消息注入正在进行的轮次，其 source 为 `a2ui-action`，紧凑 JSON 文本携带 `kind: 'a2ui_user_action'`、界面与动作标识、求值后的上下文、可选补丁，以及声明的 `includePaths` 值，或在不超过 4,096 字节时携带完整 `dataModel`，否则携带 `dataModelTruncated` 与 `dataModelKeys`。

## 浏览器呈现

[dsh-client-ui-a2ui](../../packages/client/ui-a2ui) 注册 `a2ui` 语言词典、`a2ui-surface` Conversation Node 及其键控 `conversation.chat.node` 渲染器、右侧 Workbench tab 类型、Markdown 围栏层与 General 设置行。某个会话内同一界面的所有呈现共用同一份按会话与界面 id 键控的声明 store 条目，因此未提交的数据模型编辑、停靠位置、Simple 覆盖、选中的组件 tab 以及表格排序与筛选，在对话卡片、Workbench tab、浮动面板与围栏预览之间保持一致。

对话卡片在 agent 创建界面的位置内联绘制该界面。其标题栏把界面弹出到右侧 Workbench（`destination: 'sidebar'`）或浮动面板（`destination: 'float'`），调用 `ctx.sidebarRight.openContent('a2ui', { surfaceId, title }, { key: String(surfaceId), destination })`，卡片随后以紧凑条带占位并可返回对话。停靠的 tab 绘制同一界面，并从自己的标题栏或 tab 关闭时返回对话。该 tab 类型通过 `ctx.sidebarRightTabs` 注册，id 为 `@deepseek-ai/dsh-client-ui-a2ui`，kind 为 `a2ui`，`multiple: true`，`priority: 'builtin'`；其导航参数为 `{ surfaceId, title? }`，正文与标签标题填入键控的 `sidebar.right.pane.tab` 与 `sidebar.right.pane.tab.title` 席位。

General 设置行 `a2ui-presentation`（在 `settings.general.group.display.item` 中 order 为 40）在每个界面的 `standard` 交互卡片与 `simple` 数据模型标量成员紧凑摘要之间切换。该偏好是 `ui-a2ui` Host 设置命名空间的 `presentationMode` 字段，默认 `standard`；更改会立即在本地发布并排队写入 Host，单个界面可覆盖后再返回共享偏好。`event` 动作会连同用户未提交的编辑一并分发；被拒绝的分发保留这些编辑并显示可关闭的本地化提示，已关闭的界面绘制为只读。

信息字符串为 `a2ui` 的已结算 Markdown 围栏会通过键控为 `a2ui` 的 `conversation.chat.markdown.fence` 层渲染实时预览。围栏正文是 JSON，声明嵌套 `tree` 或扁平 `root` 加 `components`，可选 `surfaceId`、`title`、`placement`、`catalogId` 与 `dataModel`；它按默认目录与限制编译。文档仍在流式输出，或正文不是合法 JSON / 不是合法界面，或渲染器抛错时，围栏保持原始代码块。围栏获得由 `fence-preview` 与 React 实例 id 派生的逐实例界面 id，共用本地 store 状态，不渲染弹出控件，并以本地化提示回应事件动作，而不是向会话分发。内置目录的 29 种组件类型覆盖布局、展示控件、表格与图表、代码与 diff 视图以及交互输入；每个组件都针对同一数据模型解析动态值，并通过共享 store 写入编辑。

## 面向模型的工具

[dsh-tool-a2ui](../../packages/interaction/tool-a2ui) 注册 `render_ui`、`update_ui` 和 `describe_ui`。提示词小节（顺序 2950）列出内置属性，`describe_ui` 按组件名返回示例。Web 的 `adaptive`、`standard`、`ptc` 和 `cordis` 预设挂载此插件。

`render_ui` 接收 `surfaceId` 与 `title`，可选的 `placement`（默认取 `defaultPlacement`）、`catalogId`、嵌套 `tree` 或扁平 `root` 加 `components`、`dataModel`、`waitForAction` 与 `timeoutSeconds`。它以结构化方式读取模型提交的树或组件列表，携带工具调用 id 将界面传给 `ctx.a2ui.createSurface`，并把被拒绝的界面转换为模型可修正的 `ToolArgsError`。未设置 `waitForAction` 时返回 `{ status: 'rendered', surfaceId, placement, componentCount }`；设置时，`timeoutSeconds` 必须是 1 到 `maxWaitTimeoutSeconds`（默认 300）之间的整数，结果为 `pending`，或携带已分发动作字段的 `action`。`update_ui` 对已保留界面应用局部变更，也可以关闭它；关闭不能与其他变更组合。`defaultPlacement` 默认 `inline`。

<!-- BEGIN GENERATED cordis-surface (gen-cordis-catalog.ts) — do not edit between markers -->

<a id="cordis-surface"></a>

## Cordis API

Generated from source by `scripts/gen-cordis-catalog.ts` (verified fresh by `pnpm run verify-cordis-catalog` in doc-sync; regenerate with `pnpm run gen-cordis-catalog`) — the language sides differ only in locale-specific paired document paths. Signature blocks use a `ts cordis-catalog` fence and keep the original source JSDoc; dispatch modes are defined in the [primer](../cordis-primer.zh.md#dispatch-modes), and the framework-inherited `ctx` API lives in [cordis-api/inherited.md](../cordis-api/inherited.md).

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

Types: [Agent](core.zh.md) · [Session](session.zh.md) · [ToolCallId](core.zh.md)

Source: [`packages/interaction/a2ui/src/index.ts`](../../packages/interaction/a2ui/src/index.ts)
<!-- END GENERATED cordis-surface -->
