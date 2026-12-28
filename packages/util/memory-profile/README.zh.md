---
description: "根据主机总内存与可用并行度，为 Desktop 和 PTC 运行时选择堆大小、工作进程数与磁盘缓存上限。"
kind: "package-library"
---

# @deepseek-ai/dsh-memory-profile

[English](README.md) | 中文

## 概述

Desktop 和 PTC 运行时的调用方可以依据同一组硬件数据设置进程上限。将总内存与可用并行度传给 `resolveMemoryProfile`，即可得到堆大小、工作进程数与磁盘缓存上限。显式指定的档位优先于按内存自动选择的档位。调用方在启动进程时应用这些上限。

## 目录

- [使用本包](#use-this-package)
- [理解实现](#understand-the-implementation)
- [进一步探索](#further-exploration)
- [已知限制与延期工作](#known-limitations-and-deferred-work)
- [开发备注](#dev-note)

-----

<a id="use-this-package"></a>
## 使用本包

在 Node 中读取一次主机数据，即可为渲染进程、Desktop Host 或 PTC 工作进程池设置上限。

```ts
import { readHostMemoryInput, resolveMemoryProfile } from '@deepseek-ai/dsh-memory-profile'

const profile = resolveMemoryProfile(readHostMemoryInput())
```

返回结果保留实测的内存与并行度。各档位的安全上限如下。

| 档位 | 总内存 | 渲染进程堆（MB） | Host 堆（MB） | 单个 PTC 工作进程堆（MB） | PTC 工作进程数 | 磁盘缓存 |
|---|---|---|---|---|---|---|
| `low` | 不超过 8 GiB | 1024 | 1536 | 256 | 2 | 64 MiB |
| `balanced` | 超过 8 GiB 且不超过 16 GiB | 2048 | 3072 | 512 | 4 | 运行时默认值 |
| `high` | 超过 16 GiB | 4096 | 4096 | 1024 | 8 | 运行时默认值 |

`ptcMaxWorkers` 取可用并行度减一，最少为一，最多为该档位的上限。`diskCacheBytes` 为 `undefined` 时，由运行时决定缓存大小。

从环境变量或配置中读取档位时，将 `parseMemoryTier(value)` 的返回值传给 `tierOverride`。空字符串或 `undefined` 表示自动选择档位。其他值必须与档位名完全一致，否则解析器会抛出 `RangeError` 并列出可选的档位名。

-----

<a id="understand-the-implementation"></a>
## 理解实现

<details>
<summary>实现细节——点击展开</summary>

只有主机数据读取函数会查询操作系统。测试或已经取得这些数据的调用方可以直接将它们传给解析函数。

| 文件 | 职责 |
|---|---|
| [`src/host.ts`](src/host.ts) | 从 `node:os` 读取总内存和可用并行度 |
| [`src/profile.ts`](src/profile.ts) | 解析覆盖值并计算所选档位的各项上限 |

</details>

-----

<a id="further-exploration"></a>
## 进一步探索

- [Desktop](../../../apps/desktop-winui/README.zh.md) 介绍渲染进程与 Host 的启动方式。
- [Node PTC 运行时](../../ptc-runtime/ptc-runtime-node/README.zh.md) 介绍工作进程的执行方式。

-----

## 已知限制与延期工作

<a id="known-limitations-and-deferred-work"></a>

- **内存压力**——档位依据物理内存总量确定。其他应用需要更多内存时，调用方可以显式选择较低档位。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者的工作上下文——点击展开</summary>

无。

</details>
