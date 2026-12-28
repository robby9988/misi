# 会话洞察与用量

[English](insights.md) | 中文

Misi 记录用量与 Session 遥测，便于查看上下文压力、轮次与步骤延迟、agent（智能体）舰队活动以及跨 Session 的用量。内置的 Web 与 Desktop 组合挂载了 `session-insights` 宿主插件，其派生的 SQLite 索引在首次查询时于 `~/.misi/storages/session-insights.db` 延迟打开；设置了 `MISI_HOME` 时为 `<MISI_HOME>/storages/session-insights.db`。

## 四个入口

- **使用洞察（Usage insights）** — 根作用域的侧栏面板，包含跨 Session 的用量分析与可编辑的参考定价目录。
- **Session `Insights` 标签** — Chat 与 Trajectory 旁边的视图，可在 `Context`、`Performance` 与 `Fleet` 子视图之间切换。
- **ContextMeter 操作** — 输入框上下文计量器上的「深度透视上下文」按钮会打开 `Insights → Context`，并关闭弹出层。
- **`/context` 斜杠命令** — 在不发送模型请求的情况下查看当前 Session 的上下文。

## 上下文、性能与舰队

`Context` 子视图显示压力指标、系统提示词、工具与消息的启发式组成环形图、指向 Session 的跳链式最大条目、系统提示词段落、已声明的工具 schema、压缩与裁剪，以及所选模型尝试的输入来源与估算大小。`Performance` 子视图按轮次和步骤列出 agent 执行、上下文模式（`Latest` 或 `Cumulative`）、输出、缓存命中、首 token、模型时间、输出速度、工具时间和总时间，并可加载更早的轮次。`Fleet` 子视图绘制父子 agent 树，展示实时状态、token 总量、缓存命中率、估算成本与会话导航。

每个 Session 的 `Insights` 标签只读取该 Session，因此历史分页与多个 Session 不会把事件错误归属。需要带原始请求头与工具载荷的完整事件日志时选择 `Trajectory` 标签；两个标签可以同时启用。

## 使用洞察面板

从侧栏打开面板即可查看跨 Session 的 KPI 卡片，然后按范围（7d、30d、90d、365d 或全部）、工作区和模型筛选。面板显示以 UTC 计算的 52 周活动热力图并支持按日下钻、每日 token 构成与缓存命中曲线、按模型和工作区的分布，以及用量最高的 Session。所有数字来自宿主插件记录的 `sessionUsageLedger` 投影。

## 参考定价目录

面板的定价页以每 100 万 tokens 的美元费率列出模型，并附带来源链接、核实日期与即将到来的计划变更。优先级为用户覆写优先，其次官方核实，最后目录回退，因此编辑覆写始终生效。新增或编辑覆写时填写路由键（提供方与模型，或仅模型）、备注、输入、输出、缓存读取、缓存写入、长缓存写入与非高峰费率，并可在模型无费率时标记为免费。

覆写通过 `session-insights` 设置记录（`pricingOverrides`）写入；当连接不允许写入设置时，面板只读并显示相应提示。启用**显示目录回退条目**可以查看参考目录未覆盖的模型；横幅会列出这些模型，便于你为其补上费率。

## 延伸阅读

- [会话查询子系统参考](../../subsystems/session-query.zh.md) — 各视图背后的持久会话读取 API。
- [会话洞察客户端 README](../../../packages/client/ui-insights/README.zh.md) — 注册、访问门控与数据来源。
- [会话用量台账参考](../../subsystems/session-query.zh.md) — `sessionUsageLedger` 投影、派生 SQLite 索引与三层定价来源。
