# Interactive surfaces with A2UI

English | [中文](a2ui.zh.md)

A2UI is Misi's declarative interactive-surface subsystem: the model composes a surface from a component catalog, and the browser renders it as a live interface you can read and act on. The shipped Web and Desktop profile mounts the A2UI client and the browser stores every surface in the Session log through `a2ui/create`, `a2ui/update`, and `a2ui/delete` events, so the surfaces survive reload and replay durably.

## What the model can do

The `adaptive`, `standard`, `ptc`, and `cordis` presets expose three tools. `describe_ui` looks up component examples, `render_ui` creates one surface (inline by default, or in the sidebar or a floating panel), and `update_ui` changes or closes a surface the Session already retains. The `minimal` preset exposes none of these tools.

A surface is compiled against the built-in catalog (`dsh.a2ui.v1`), which renders 29 component types shared by every presentation. Bindings are JSON Pointers over one reactive data model, so `update_ui` can patch the data model, components, title, root, or placement for a partial change without re-rendering the whole surface. A `render_ui` call may pass `waitForAction: true` to hold for the user's action up to its timeout; an action, a close, or the timeout settles the wait while the surface stays usable.

## Three presentations

- **Chat inline card** — the surface renders where the agent created it. Its header pops the surface into the Right Workbench or a floating panel, and the card then shows a compact strip that returns it to the chat.
- **Right Workbench tab** — a docked tab (the keyed tab of the right sidebar) that draws the same surface and returns it to the chat from its header or when the tab closes. Several surfaces can stay docked at once.
- **Markdown `a2ui` fence preview** — a settled `a2ui` fence in a document renders as a live preview. While the document streams or the body is not a valid surface, the fence stays source, and a fence preview has no surface to dispatch into.

Every presentation of one surface in a Session shares one local state, so uncommitted data-model edits, the docked location, the Simple override, component tabs, and table sorting agree across the Chat card, the Workbench tab, the floating panel, and a fence preview.

## Standard mode and Simple mode

Settings → General has an **Interactive surfaces** row that switches every surface between **Standard (interactive cards)** and **Simple (compact summary)** of the data model's scalar members. One surface can override the preference locally and return to it.

## Actions

An `event` action dispatches into the owning Session together with the user's uncommitted edits. When the dispatch is refused, those edits are kept and a dismissible localized notice appears. A closed surface stays readable and draws read-only, and a fence preview answers an event action with the same quiet notice.

## Further Exploration

- [A2UI subsystem reference](../../subsystems/a2ui.md) — events, projection, component catalog, and tool contracts.
- [Model-facing tools README](../../../packages/interaction/tool-a2ui/README.md) — `render_ui` and `update_ui` configuration and waits.
- [A2UI browser client README](../../../packages/client/ui-a2ui/README.md) — renderers, simple mode, and the shared surface store.
