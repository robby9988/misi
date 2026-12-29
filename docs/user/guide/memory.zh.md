# 持久记忆

[English](memory.md) | 中文

Misi 会在不同 Session 之间保留持久的用户与项目记忆，同时不使模型的 KV Cache 前缀失效。内置的 Web 与 Desktop 组合默认挂载本地提供方；记忆保存在 `~/.misi/memory`，设置了 `MISI_HOME` 时为 `<MISI_HOME>/memory`。

## 模型能做什么

`preset-adaptive`、`preset-standard`、`preset-ptc` 和 `preset-cordis` 预设向模型提供四个记忆工具：`memory_search`、`memory_read`、`memory_write` 和 `memory_delete`。`preset-minimal` 预设不提供其中任何一个。`memory_search` 按关键词匹配标题、摘要和正文，并可按范围、类别和生命周期状态筛选；`memory_read` 返回单条记录；`memory_write` 在准入检查后保存或更新一条记忆；`memory_delete` 永久删除一条目录（记录）。

Misi 在会话开始时注入一份冻结的 `MEMORY.md` 基线快照，并在每个 `compaction/summary` 检查点之后再次注入。两次注入之间基线保持不变，因此提示词前缀仍可缓存。显示为 `[stale: ...]` 的记录是未核实的，模型在依赖它之前会检查所引用的文件。

## 自动提取

当 `llm` 和 `sessionQuery` 服务可用时，后台提取器会在空闲轮次间隔（默认：每 6 轮且 transcript（文本记录）至少 800 字符）以及压缩摘要之后提出新记忆候选。候选经过双轨噪声过滤并归为 `auto-high` 或 `auto-low`，在提升之前处于 `candidate` 状态。除非设置了 `autoExtract.provider` 和 `autoExtract.model`，提取会复用当前 Session 最近一次应答所用的路由。

## 本地存储与 Muse 治理

- 用户范围的记忆位于 `<MISI_HOME>/memory/user/MEMORY.md`，每条记录各有一个文件 `entries/<id>.md`。
- 项目范围的记忆位于 `<MISI_HOME>/memory/projects/<workspaceKey>/`。工作区键对规范 `.git` 共享目录作答希，因此一个仓库及其所有关联的 Git worktree 共用同一份项目存储。
- `MEMORY.md` 是按 UTF-8 字节限长的索引（每个范围默认上限 4096 字节）；每个范围默认最多保留 200 条未存档记录。
- `StorageDomain` 表 `memory_ledger.entries` 与 Markdown 文件并列，记录命中次数、已核实路径的摘要和熵元数据。
- 记录类别为 `user`、`feedback`、`project` 和 `reference`；生命周期状态为 `active`、`candidate`、`stale` 和 `archived`。
- 记忆是带 YAML frontmatter 的普通 Markdown 文件，始终可由人直接编辑。Muse 治理会在记录引用的文件发生变化时将其标为 `stale`，在 30 天后把零命中且未固定的活跃记录衰减为 `archived`，而已固定的记录豁免衰减。`/memory maintain` 会调和对账手工编辑、路径漂移和衰减，然后重写 `MEMORY.md`。

## `/memory` 斜杠命令

`/memory` 斜杠命令在同样的 `preset-adaptive`、`preset-standard`、`preset-ptc` 和 `preset-cordis` 预设中可用。它在人工侧运行，其输出从不进入模型请求。

- `/memory` 或 `/memory status` — 显示工作区键、各状态计数、基线字节数以及主要的活跃与候选记录。
- `/memory list [active|candidate|stale|archived|all]` — 按生命周期状态筛选并列出记录。
- `/memory show <id>` — 以 `recordHit: false` 显示完整元数据和正文，因此查看不会推高 `hitCount`。
- `/memory pin <id>` 或 `/memory unpin <id>` — 切换 `MEMORY.md` 中的固定状态与衰减豁免。
- `/memory promote <id>` — 把 `candidate`、`stale` 或 `archived` 记录重新提升为 `active`。
- `/memory archive <id>` 或 `/memory delete <id>` — 存档或永久删除一条记录。
- `/memory maintain` — 对账磁盘编辑、运行路径漂移检查并应用零命中衰减。

## 原生记忆还是 MCP 记忆服务

原生记忆开箱即用、无需配置，适合模型跨 Session 携带的用户级和项目级事实。当你需要第三方知识图谱或由多个客户端共享的服务时，可以选择外部 [MCP 记忆服务](./mcp-memory.zh.md)；两者可以并存运行。

## 延伸阅读

- [记忆子系统参考](../../subsystems/memory.zh.md) — `ctx.memory` 契约、类型和治理规则。
- [本地记忆提供方 README](../../../packages/memory/memory-local/README.zh.md) — Markdown 布局与配置字段。
- [模型记忆工具 README](../../../packages/memory/tool-memory/README.zh.md) — 基线注入与工具配置。
