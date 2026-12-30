---
description: "查询压缩检查点，管理会话中已记录的工具结果、技能、记忆和工作区指令。"
kind: "package-reference"
---

# @deepseek-ai/dsh-tool-recall

[English](README.md) | 中文

## 概述

用 `history_search` 和 `history_read` 只读回查压缩检查点。启用 `manageContext` 后，模型可以检查已记录的输入，并为后续请求收起符合条件的正文。

## 目录

- [使用本包](#use-this-package)
  - [管理会话上下文](#manage-tool-results)
- [理解实现](#understand-the-implementation)
- [延伸阅读](#further-exploration)
- [开发备注](#dev-note)
- [模型体验](#model-experience)
- [已知限制与延期工作](#known-limitations-and-deferred-work)

-----

<a id="use-this-package"></a>
## 使用本包

工具发现将“搜索历史对话”关联到按字面文本检索片段的 `history_search`，将“读取检查点原文”关联到需要检查点 ID 的 `history_read`。两者都只覆盖当前会话中已压缩的内容。

检查点页脚和检索命中都能提供 `checkpoint`。已知 ID 时可以直接读取原文。

将本插件与 `sessions`、`tools`、`systemPrompt` 及 `sessionQuery` 提供方（例如 `dsh-session-query-sqlite`）一同挂载。

<a id="manage-tool-results"></a>
### 管理会话上下文

桌面端 [adaptive 预设](../../bundle/desktop-app/presets/adaptive.patch.yml)启用了 `tool-fs.readQuery` 和 `tool-recall.manageContext`。模型决定需要哪些信息。文件插件读取文件，回查插件决定下一次请求呈现哪些内容，Session 保存原始记录和替代关系。

| 当前任务 | 调用入口 | 返回内容 |
|---|---|---|
| 首次直接读取文件，已知关键词 | `read({file_path: "deploy.log", query: "Connection refused", contextLines: 1})` | 读取窗口内的命中行和相邻行 |
| 从先前结果中找关键词 | `context_search({query: "Connection refused", contextLines: 1})` | 可见和已收起结果中的匹配片段，可用 `seq` 限定范围 |
| 知道结果编号和行号 | `context_read({seq: 17, line: 901, lines: 1})` | 已记录的第 901 行，即使原文件后来被覆盖 |
| 查找编号或估算开销 | `context_list({})` | 按时间倒序列出编号、原始消息估算、收起状态和 `canHide` |
| 收起可恢复的正文 | `context_hide({seq: 17})` | 后续请求用引用替代原文，重复收起的新增节省量为零 |

按需加载模式下，用 `load_tools` 请求所需工具，下一步即可使用。已有编号时可以直接使用它。已声明的管理操作可以和独立的业务操作放在同一条模型回复中。

#### 管理可见性与选择

用 `context_manage({action: "inspect"})` 查看当前消息估算量 `tokens`、受保护编号 `protectedSeqs`、`kept` 中的剩余轮数和命名选择 `selections`。在 `seqs` 中传入最多 `maxSearchLimit` 个互不重复的原始编号。只能更改当前会话内替换历史核验通过的现有条目。

使用 `context_manage({action:"autoFold",source:"skill-catalog",turns:3})` 可让新目录在首次进入步骤后、下次准备输入时收起。也可选择 `memory-baseline`。轮数包含当前轮。用 `inspect` 查询 `policies`，用 `stopFold` 加来源名取消。收起要求能取回原文，已保护的记录优先保留。

| 操作 | 参数 | 效果 |
|---|---|---|
| `restore` | `seqs: [17, 21]` | 原位将引用、预览或匹配片段恢复为原文，仍可用原编号再次收起。 |
| `keep` / `release` | `seqs: [17]`，保留时另传 `turns: 2` | 恢复原文并在当前轮和下一轮禁止手动和预算收起，或提前解除保护。到期后可再次收起。 |
| `budget` | `maxTokens: 2000` | 按从旧到新的顺序执行一次收起，只处理符合条件的完整消息。引用和受保护的消息也计入预算。`overBudget` 表示超出量。 |
| `save` / `apply` / `delete` | `name: "debug"`，保存时另传 `seqs: [17, 21]` | 保存或覆盖选择、恢复全部成员或删除名称。任一成员失效时整组恢复失败。 |

保留期、策略和名称从当前 Session 直接调用工具成功的结果中回放。中断后，`unconfirmedCalls` 列出本会话中结果缺失或执行结果未知的 `context_manage` 调用编号。部分替换可能已生效，重试前先检查 `context_list`。恢复会话时，自动收起会重新核对最后一步新增的输入，等到注入后有助手回复记录才收起。

分叉会话从空选择和空保护列表开始。选择只保存编号，预算估算仅覆盖列表中的消息。恢复原文可能使 `savedMessageTokensEstimate` 为负数，并从第一处替换起改变缓存前缀。

#### 选择来源

`context_list` 和 `context_search` 将当前会话的记录按 `seq` 降序合并。翻页时保持 `source` 筛选条件。例如，`context_search({source: "agent-instructions", query: "build"})` 搜索本会话已呈现的工作区指令。将返回的 `seq` 交给 `context_read` 即可按行取回。结果列出来源和工具名，注入消息的工具名字段沿用来源名。

| 来源 | 记录的正文 | 收起条件 |
|---|---|---|
| `tool` | 已结束步骤中的成功单文本工具结果 | 检查 `canHide` |
| `skill-catalog` | 技能目录或更新 | 检查 `canHide` |
| `skill-invocation` | 用户显式调用的技能指令 | 受保护 |
| `memory-baseline` | 冻结的记忆索引 | 检查 `canHide` |
| `agent-instructions` | 工作区基线和局部规则变更，按原顺序拼接文本块 | 受保护 |

[输入回查](src/sources.ts)使用已记录的正文。当前可用技能、记忆修改和规则更新由各自插件管理。收起操作保留来源元数据和底层数据。回查片段作为历史证据，执行时遵循当前规则。普通用户消息、继承记录、管理工具自身输出和其他机制替换的记录均排除在外。

#### 如何定位原文

文件检索优先于自动预览。[文件工具](../../fs/tool-fs/src/read.ts)先执行权限检查和有界读取。[回查插件](src/input/references.ts)只检索最终记录正文中的文件行，排除路径、行号前缀和页脚。空命中只覆盖该次读取范围。检查 `offset`、`recordedLines`、`totalLines` 和 `footer`，决定是否继续读取。命中页放不下时，`nextFileLine` 指向首个未返回的匹配文件行。 只有该步骤仍能直接调用或加载原有的 `context_read` 和 `context_search` 时才替换正文。

`seq` 标识会话内的原始结果。`fileLine` 是文件行号，`resultLine` 是包含文件头的结果行号。例如文件第 1383 行可能在结果第 1386 行。用 `context_read` 回查时，传 `line: 1386`。跨结果搜索返回的 `line` 和 `startLine` 分别指匹配行和片段首行，均从结果第一行起算。

[关键词检索](src/search.ts)忽略大小写，按字面匹配，每行返回一次。保持查询条件，把 `next` 传给 `cursor` 续查。查询和单条片段的长度上限是 `snippetContextChars` 与 `maxReadChars - 6` 的较小值，按 UTF-16 码元计，省略标记另计。每页最多 `defaultSearchLimit` 条，片段总长不超过 `maxReadChars`。列表用 `before: nextBefore` 翻页，原文用 `offset: nextOffset` 在相同行范围内按 Unicode 码点续读。

仅当引用能节省 Token 时，才允许收起当前可见的最新技能目录或记忆基线。即使元数据相同，旧条目也保持只读，摘要之前的记忆基线同样只读。收起后，引用可见期间仍可用原编号取回。引用被压缩后，可从检查点回查。

#### 如何选择取回方式

`context_list` 提供原始结果编号 `seq`、消息估算 `tokens`、含头尾的总行数 `lines` 和顺序读完所需的页数 `readPages`。`view` 区分原文 `full`、首尾预览 `preview`、命中片段 `matches` 和收起引用 `hidden`。兼容字段 `hidden` 对后三种替代形式均为真。收起前检查 `canHide`。

当前[分页计算](src/cost.ts)按每页 `readPageChars` 个 Unicode 码点计算。检索每页最多命中 `searchPageHits` 行，也可能提前用完片段预算。预览记录生成时的两项上限，配置变更后可查列表获取当前值。即使原文跨多页，已知行范围也可能一次取完。模型自行决定取回多少，计费取决于完整请求。

#### 何时改变下一次输入

下一步的运行环境快照可附带上一步仍可见的大结果编号、工具名、消息 Token 估算、行数和页数。桌面端 adaptive 的引用阈值为 8192 个 UTF-16 码元。未指定检索条件的 `read` 结果达到 32768 个码元时，下一次请求收到带取回开销的预览。文件命中结果附带原文页数和每页检索上限。恢复工具不可用时保留普通读取结果。

收起或选取片段时，Session 一次写入计量调整与替代事件。原文仍可按编号回查，取回的片段会成为新的工具结果。节省量仅针对被替代的消息。排查时用 `pnpm tasks <session.jsonl> --feedback` 检查结果替代，用 `--inputs` 检查环境快照与工具声明。

### 最小可用组合

```yaml
- name: '@deepseek-ai/dsh-session'
- name: '@deepseek-ai/dsh-session-query-sqlite'
- name: '@deepseek-ai/dsh-compact-recallable'
- name: '@deepseek-ai/dsh-tool-recall'
```

### 配置项

所有配置均为可选，并在加载时校验：

| 字段 | 默认值 | 含义 |
|---|---|---|
| `manageContext` | `false` | 启用[上下文工具](src/output/controls.ts)。列表页大小取自 `defaultSearchLimit`，读取页大小取自 `maxReadChars`。 |
| `previewReadThreshold` | `0` | 自动预览的最低结果长度。0 关闭预览，正值要求启用 `manageContext`。 |
| `referenceThreshold` | `0` | 开启管理时，给上个已完成步骤中长度达到此阈值的合格结果附上引用。按 UTF-16 码元计，0 关闭提示。桌面端 adaptive 取 8192。 |
| `maxReadChars` | `8000` | 单页 `history_read` 返回的最大字符数；需为 `>= 256` 的安全整数。 |
| `defaultSearchLimit` | `10` | `history_search` 默认返回的最大命中数；需为 `>= 1` 的安全整数。 |
| `maxSearchLimit` | `50` | `history_search` 允许的最大 `limit`；需为 `>= defaultSearchLimit` 的安全整数。 |
| `snippetContextChars` | `160` | 每条字面量命中片段的目标窗口长度；需为 `>= 20` 的安全整数。 |

-----

<a id="understand-the-implementation"></a>
## 理解实现

<details>
<summary>实现内部细节 — 点击展开</summary>

### 从会话日志回查压缩检查点

两个工具均不维护索引或侧车缓存。每次调用都通过 `ctx.sessionQuery.readSession(exec.agent.session.id)` 读取调用方会话（非智能体调用方会被 `RecallError` 的 `RECALL_AGENT_REQUIRED` 错误拒绝）。`history_read` 解析已提交的 `compaction/summary` 事件（不存在的序号及孤立的 `compaction/start` 序号会被 `RECALL_CHECKPOINT_NOT_FOUND` 拒绝），通过 `renderTranscriptEvents(..., { labelStateCheckpoints: true })` 渲染其 `shadowedSeqs`（使被取代的状态检查点保留 `[prior state checkpoint]` 标签与原始页脚），并按 UTF-16 代理对安全边界切片。`history_search` 在所有已提交 `compaction/summary` 的遮蔽跨度（或指定单个检查点）上执行不区分大小写的字面量扫描，返回 `scannedCheckpoints`、`scannedEvents`、`matched`、`truncated`，以及在零命中时指向 `history_read` 的字面量检索提示 `hint`。

### 源码地图

| 文件 | 职责 |
|---|---|
| [`src/index.ts`](src/index.ts) | Cordis 插件入口（`name`、`inject`、`Config`、`apply`、`RecallError`）、`tool:recall` 章节及工具注册 |
| [`src/config.ts`](src/config.ts) | 加载期校验与默认值解析 |
| [`src/errors.ts`](src/errors.ts) | `RecallError` 子类与稳定错误码 |
| [`src/recall.ts`](src/recall.ts) | 检查点 ID 解析、代理对安全分页及字面量搜索辅助函数 |
| [`src/input/references.ts`](src/input/references.ts) | 下一步的结果引用、文件命中与预览 |
| [`src/output/controls.ts`](src/output/controls.ts) | 列表、检索、取回与收起 |
| [`src/retention.ts`](src/retention.ts) | 为输入和输出回放保留期、来源策略和命名选择 |
| [`src/output/management.ts`](src/output/management.ts) | 规划预算收起和恢复 |
| [`src/context.ts`](src/context.ts) | 结果筛选、恢复依据和原子替换 |
| [`src/search.ts`](src/search.ts) | 逐行匹配、片段长度限制和续查游标 |

</details>

-----

<a id="further-exploration"></a>
## 延伸阅读

- [压缩接缝](../compaction/README.zh.md) — 共享的页脚格式化/解析与 `renderTranscriptEvents`。
- [可召回压缩后端](../compact-recallable/README.zh.md) — 生成引用 `history_read` 的冻结索引存根与状态检查点。
- [会话查询](../../session-query/session-query/README.zh.md) — 异步且经重放校验的日志读取。

-----

<a id="dev-note"></a>
## 开发备注

<details>
<summary>维护者的工作上下文 — 点击展开</summary>

无。

</details>

-----

<a id="model-experience"></a>
## 模型体验

### 系统提示词章节

#### 模型看到的内容

挂载本插件时，`tool:recall` 以 `TOOL_RECALL` 顺序注册，使用下方静态文本并在卸载时附带静态退役提示。

##### Prompt section text

```markdown
Compacted history checkpoints end with a footer naming their checkpoint id (for example `[checkpoint c12: ...]` or `[state checkpoint c12: ...]`).
Use `history_search` for case-insensitive literal lookup across all shadowed spans (including spans behind superseded state checkpoints).
Use `history_read` with a checkpoint id and optional `offset` cursor to read the original conversation transcript verbatim.
```

#### Token 影响

静态 `tool:recall` 章节在每次请求上增加少量固定提示词 Token 开销；仅在插件卸载后才会被退役提示替换。

#### KV 缓存影响

由于该章节文本与两个工具定义均为不随压缩进度变化的静态字符串，跨轮压缩期间保持逐字节一致并保留缓存前缀。

### 历史召回工具

#### 模型看到的内容

模型可调用 `history_read`（`checkpoint`、可选 `offset`、可选 `limitChars`）和 `history_search`（`query`、可选 `checkpoint`、可选 `limit`）。返回值为包含渲染后会话转录分页或带覆盖统计与零命中 `hint` 的字面量片段 JSON 字符串。

#### Token 影响

召回输出受单页 `maxReadChars` 以及 `history_search` 的 `maxSearchLimit` 条、每条 `snippetContextChars` 字符片段上限约束。

#### KV 缓存影响

工具结果作为普通 `tool/result` 消息追加到上下文尾部，不影响先前的缓存前缀。

## 已知限制与延期工作

<a id="known-limitations-and-deferred-work"></a>

- **仅支持字面量搜索** — `history_search` 执行不区分大小写的字面量子串匹配；正则表达式、结构化 JSON 查询和语义检索已延期。
- **每次调用读取完整日志** — 每次调用均对实时会话日志执行 `ctx.sessionQuery.readSession()`，不含侧车 FTS 索引。
- **常驻注册** — 即使在从不触发压缩的短会话中，工具与提示词章节仍保持注册；懒注册已延期。
- **仅限当前会话** — 跨会话召回不在本包范围内。
