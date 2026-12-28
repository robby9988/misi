# Session insights and usage

English | [中文](insights.zh.md)

Misi records usage and Session telemetry so you can inspect context pressure, turn and step latency, agent fleet activity, and cross-Session spend. The shipped Web and Desktop profile mounts the `session-insights` Host plugin, whose derived SQLite index opens lazily at `~/.misi/storages/session-insights.db`, or `<MISI_HOME>/storages/session-insights.db` when `MISI_HOME` is set.

## Four entry points

- **Usage insights** — the root-scoped sidebar panel with cross-Session analytics and the editable reference pricing catalog.
- **Session `Insights` tab** — the view beside Chat and Trajectory, which switches between `Context`, `Performance`, and `Fleet` sub-views.
- **ContextMeter action** — the `Inspect context` button in the composer context meter opens `Insights → Context` and dismisses the popover.
- **`/context` slash command** — inspects the current Session's context without sending a model request.

## Context, Performance, and Fleet

The `Context` sub-view shows the pressure gauge, a heuristic composition donut of system prompts, tools, and messages, the largest items with jump links into the Session, system prompt sections, declared tool schemas, compactions and prunes, and the input sources and estimated sizes of a selected model attempt. The `Performance` sub-view lists turns and steps with agent execution, context mode (`Latest` or `Cumulative`), output, cache hit, first token, model time, output speed, tool time, and total time, and it can load earlier turns. The `Fleet` sub-view draws the parent-child agent tree with live status, token totals, cache hit rate, estimated cost, and session navigation.

Each Session's `Insights` tab reads that Session only, so history paging and multiple Sessions never cross-attribute events. Choose the `Trajectory` tab when you need the full event ledger with raw request headers and tool payloads; both tabs can stay enabled together.

## The Usage insights panel

Open the panel from the sidebar to review cross-Session KPI cards, then filter by range (7d, 30d, 90d, 365d, or all), workspace, and model. It shows a 52-week activity heatmap in UTC with day drill-down, a daily token mix with the cache-hit curve, breakdowns by model and by workspace, and the top sessions. All figures come from the `sessionUsageLedger` projection that the Host plugin records.

## Reference pricing catalog

The panel's pricing tab lists model rates in USD per 1M tokens with source links, verification dates, and upcoming scheduled changes. Precedence is user override, then official verified, then catalog fallback, so editing an override always wins. Add or edit an override with its route key (provider and model, or model only), note, input, output, cache read, cache write, long cache write, and off-peak rates, and mark an entry free where the model has none.

Overrides are written through the `session-insights` settings record (`pricingOverrides`); when the connection cannot write settings, the panel is read-only and shows that notice. Enable **Show catalog fallback entries** to see the unpriced models that the reference catalog does not cover; a banner lists them so you can add rates for them.

## Further Exploration

- [Session query subsystem reference](../../subsystems/session-query.md) — the durable session-read API behind every view.
- [Session insights client README](../../../packages/client/ui-insights/README.md) — registration, access gates, and data sources.
- [Session usage ledger reference](../../subsystems/session-query.md) — the `sessionUsageLedger` projection, derived SQLite index, and three-tier pricing sources.
