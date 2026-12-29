# 开发指南

[English](development.md) | 中文

搭建教程引导新贡献者从准备前置条件开始，直到检出目录通过检查。后面的贡献者参考介绍仓库布局、日常工作流和 CI 组织方式。设计依据与实现细节属于链接的 Agent Note 和脚本。

<a id="setup-tutorial"></a>

## 搭建教程

### 前置条件

- Node.js 要求 24.22.3 或更高的 24.x 版本，或 26.13.1 或更高版本。CI 覆盖 24.22.3、最新的 24 和 26；见 [Node 引擎下限 Agent Note](../.agents/notes/implemented/process/2026-10-15-node-24-runtime-floor.zh.md)。
- 启用 Node.js TypeScript 类型剥离。仓库构建脚本用 tsdown 的 native 配置加载器加载 `tsdown.config.ts`，因此当 `NODE_OPTIONS` 含 `--no-experimental-strip-types` 或 Node.js 构建缺少 TypeScript 支持时会失败；`pnpm run build` 会先检查这一条件并指出原因。
- 启用了 Corepack 的 pnpm。仓库在 `package.json` 中固定使用 `pnpm@11.28.5`；如果 `pnpm --version` 无法通过 Corepack 解析，请先运行 `corepack enable`。
- Git 2.26 或更高版本；钩子设置会启用 Git 的 worktree 专属配置扩展。
- 可选：一个 DeepSeek API key，用于 Web 和 headless 演示以及真实 API 的 e2e 测试。

### Windows 与 WSL 2

在 Windows 上，可以使用原生工具开发，也可以通过 WSL 2 使用 Linux 环境。WSL 2 既可用于验证 Linux 行为，也可在原生依赖编译或文件系统权限阻碍 Windows 开发时提供使用 Linux 工具链的途径。每种环境都需要准备相应的运行时、编译工具和权限；WSL 是可选项。

将检出目录、已安装的依赖和工具链放在同一操作系统环境中。使用 WSL 2 时，将检出目录放在 Linux 文件系统中；使用 Windows 原生工具时，则使用 Windows 文件系统。跨两种文件系统访问会给 Git、依赖安装和构建等 I/O 密集型操作增加开销。参见微软的[文件存储与性能指南](https://learn.microsoft.com/en-us/windows/wsl/filesystems#file-storage-and-performance-across-file-systems)。

在每种环境中分别安装依赖，因为不同操作系统使用的原生二进制和链接可能不同。测试结果适用于执行测试的环境；Windows 特有行为仍需在原生 Windows 上验证。

### 首次搭建

pnpm 使用严格的符号链接布局，让未声明的依赖直接失败，而不是依赖提升。依赖的构建脚本必须明确列入 `pnpm-workspace.yaml` 的允许列表。

在仓库根目录安装依赖：

```sh
pnpm install
```

安装过程还会通过 `scripts/install-lefthook.mjs` 配置 worktree 本地的 Lefthook 钩子。[worktree 本地钩子 Agent Note](../.agents/notes/implemented/process/2026-07-27-worktree-local-lefthook.zh.md) 负责钩子路径的安全约定。

DevTools 前端通过固定版本的 npm 源码包和 Vite 在本地编译。依赖安装完成后，构建不需要网络连接或安装浏览器。workspace 与发布包的安装过程都不运行 DevTools 资源下载 hook；发布的 Inspector 包包含已构建的前端。

如果依赖是从缓存恢复或 `postinstall` 被跳过而导致钩子缺失，请手动安装：

```sh
node scripts/install-lefthook.mjs
```

如果包装脚本拒绝现有 Git 配置或报告陈旧锁，请遵循其诊断和所链接的 Agent Note，不要凭猜测编辑 worktree 元数据。移动检出目录后，请重新运行包装脚本以重新生成自有路径。

新克隆后请先运行一次类型检查：

```sh
pnpm run typecheck
```

`pnpm run typecheck` 成功退出即表示搭建完成。

## 贡献者参考

<a id="typescript-project-layout"></a>

### TypeScript 项目布局

根解决方案引用 Host 聚合项目。各 TypeScript 包提供各自的项目引用。WinUI 使用 .NET 单独构建。

| 文件 | 角色 | 是否构成 program？ |
|---|---|---|
| `tsconfig.json` | solution 根：`extends` base、`files: []`、引用 Host aggregate。它是 tsserver 发现入口，也是显式执行整张 Project Reference 图时的入口；经继承的 `paths` 充当 tsx 运行 `scripts/` 时的解析配置。 | 否 |
| `tsconfig.host.json` | Host 包、示例、测试、脚本和网站。 | 是 |
| `tsconfig.base.json` | 共享 compilerOptions 与源码 `paths` 映射。同时是各 vitest 配置让 vite-tsconfig-paths 指向的解析门面：它没有 `include`，因此其 `paths` 适用于任何 importer。 | 否 |

全仓 TypeScript 程序使用 `tsconfig.host.json`。共享基础配置省略 `include` 和 `files`，让各包项目自行选择文件。

| 场景 | 命令 |
|---|---|
| 构建原生插件、生成 Typert 声明、编译包引用并打包 Host 库 | `pnpm run build:artifacts` |
| 根据这些声明检查聚合测试和脚本程序 | 最近一次产物构建后运行 `pnpm run build:check` |
| 一次完成构建与检查 | `pnpm run build` |
| 生成元数据并检查包引用和 Host 聚合项目，省去打包步骤 | `pnpm run typecheck` |
| 根据 Host 声明检查文档示例 | `pnpm run doc-typecheck` |

[构建调度器](../scripts/build.ts)安排步骤顺序。`DSH_GATE_CONCURRENCY` 限制并发步骤数。聚合检查依赖磁盘上已有的包声明。修改包源码后请重新构建。

编译、打包、静态检查和文档类型检查在每个消费者运行前后验证同一批 Typert 产物。验证失败及恢复方式见[产物一致性规则](../packages/typert/generator/README.zh.md#artifact-consistency-and-failures)。

静态分析和测试通过 base 的 `paths` 映射把工作区 import 解析到 `src`，且必须在干净树上通过；消费构建产物 `lib/` 的门禁显式声明该依赖。生成的 Host-for-Client Remote 声明是有意设置的例外：公共 `typecheck`、`lint` 和 `doc-typecheck` 命令会先生成这些声明，而内部 `*:contracts-ready` 脚本假定调用它的公共命令或调度器门禁已经依赖 Typert 约定生成阶段或完整构建。门禁准备约定见 [Typert Remote Agent Note](../.agents/notes/implemented/architecture/2026-08-02-typert-remote-method-calls.zh.md)。

业务服务在 Host 使用 `@Remote` 或 `@RemoteScope` 声明可调用方法；Host 构建生成 Host-for-Client 类型与运行时贡献，Client 的 `api-remotes` 组合加载这些贡献并挂到 `ctx.remote` 与作用域 `agentCtx.remote` namespace。两侧的生成产物、装配关系、SRC 开发回退和 Web 构建顺序见 [API Gateway](api-gateway.zh.md)。

如果相关的本地检查需要使用构建后的包产物，请先构建一次：

```sh
pnpm run build
```

`pnpm run hygiene` 包含 `publint`（用构建出的 `lib/*.js` 文件校验包入口点）和 `verify-node-next-types`（用一个临时的 NodeNext 消费方校验构建出的声明文件）。新 worktree 在 `pnpm run build` 运行之前没有打包的 JS 和声明文件；普通提交和推送无需构建，除非所选检查会使用这些产物。

### 环境变量

真实的 DeepSeek 适配器和需要密钥的 agent 演示从环境变量或仓库根目录一个被 gitignore 的 `.env` 文件读取凭证：

```sh
DEEPSEEK_API_KEY=sk-...
DEEPSEEK_BASE_URL=https://... # optional
```

`DEEPSEEK_BASE_URL` 可选，默认为公开 API。e2e 与 Web 的 Vitest 配置，以及 `DSH_SNAPSHOT=record` 时的快照配置，会自行加载根目录 `.env`；而从仓库根目录启动的 `pnpm misi` 和 `pnpm run demo:ptc` 会把它当作项目 `.env` 读取，项目 `.env` 不能设置 `DEEPSEEK_BASE_URL`，因此这些启动需要导出该变量，或把它写入 `$MISI_HOME/.env`。请勿提交真实凭证。未设置 `DEEPSEEK_API_KEY` 时，真实 API 的 e2e 套件会自动跳过。

### Git 集成

`.i18n.yaml` 记录使用 Git 默认文本合并。只有当两个分支都修改了同一标题分节中的语言特有内容时，记录才会冲突；先解决 Markdown 冲突，再重新运行 `pnpm run verify-translation-pairing --write <pair>`。如果 `pre-merge-commit` 拒绝原本能干净完成的合并，Git 会把完整结果留在暂存区但不创建提交；请修复失败后运行 `git commit`，或运行 `git merge --abort`。

lefthook 在 `lefthook.yml` 中配置，作为快速的本地检查点：

- `pre-commit` 对照暂存的配对文档 blob 校验暂存的配对记录，使用不加载项目的 `.oxlintrc.staged.json` 配置验证暂存文件，并通过一次有界重试应用 Oxlint 修复，然后检查暂存 diff 中的空白错误，在 pi-ai 提供方元数据的输入或生成文件已暂存时校验元数据，并运行 vendor manifest（元数据清单）守卫；
- `pre-merge-commit` 在 Git 创建自动合并提交前执行同样以索引为准的配对检查；
- `pre-push` 运行 `pnpm run typecheck`；该命令先不打包地生成 Typert 约定，再运行 Client TypeScript 检查，并检查两个 aggregate。仅当每个被推送的 ref 都是删除，或只改动文档（`.md`、`.mdx` 和 `.i18n.yaml`）时，钩子才跳过该类型检查；任何其他路径、标签或无法判定的 ref 仍会运行它。设置 `DSH_PRE_PUSH_TYPECHECK=1` 可强制运行类型检查。在内存不超过 18 GiB 的本地机器上，`pnpm run typecheck` 会串行执行各步骤，除非 `DSH_BUILD_SERIAL=0` 恢复重叠执行；`--serial` 和 `DSH_BUILD_SERIAL=1` 会强制串行。

vendor manifest 守卫检查 `vendor/*/src` 下的改动是否连同对应的 `vendor/README.md` manifest 更新一起暂存。请在编辑 vendor 代码前先阅读负责该包的 README。

pi-ai 检查会在内存中重新生成预期元数据。数据过期时，检查拒绝提交，不改写或暂存文件。修改 pi-ai 依赖或生成器后，请按包内的[提供方元数据更新步骤](../packages/llm/llm-pi-ai/README.zh.md#generated-provider-metadata)操作。

除限定范围的配对和提供方元数据检查外，这些钩子有意不运行测试、快照、文档检查、构建或 `hygiene`。贡献者只运行一次[与改动行为相关的检查](../AGENTS.md#run-relevant-checks-locally)；CI 负责全量覆盖率门禁、构建产物冒烟测试，以及 Node 24.22.3、最新的 24 和 26 兼容性矩阵。本地钩子可以被跳过，也可能没有安装，因此 CI 的静态 lane 会重复空白检查：对拉取请求自它与基础分支的合并基点（merge base）以来的改动运行 `git diff --check`。

贡献者可以选择运行 `pnpm run check:all`，执行全面的本地门禁集。该命令独立于 Git 钩子，也不是对 agent 的指令。

在 CI 之外（`CI` 不为 `true`），默认 worker 数遵循[本地 worker 预算](../scripts/parallelism.ts)：门禁调度器、`build`、`typecheck`、Oxlint 与 publint 为 12，Vitest fork 与本地覆盖率为 48。`doc-sync`、`test:docs`、`hygiene` 与 `check:all` 最多同时运行 8 个门禁，CI 中同样如此。`os.availableParallelism()` 报告的是宿主 CPU 数而不是容器的 CPU 配额，因此不设上限的默认值会在共享主机上超额订阅。CI 仍使用 runner 的 CPU 数。`DSH_GATE_CONCURRENCY`、`DSH_OXLINT_THREADS`、`DSH_COVERAGE_MAX_WORKERS` 与 Vitest 的 `--maxWorkers` 可覆盖这些默认值。

`scripts/run-oxlint.ts` 可通过 `--batched` 或 `DSH_OXLINT_BATCHED=1` 将 Host 文件按包分批顺序执行。在 CI 之外，如果机器或容器的内存不超过 18 GiB，全仓类型感知 Lint 会自动采用此模式。每个批次最多包含 800 个文件。每个批次退出后才会启动下一批次，从而释放 TypeScript 分析占用的内存。在此类机器上，本地 Oxlint 默认最多使用两个工作线程；显式设置的 `DSH_OXLINT_THREADS` 或 `--threads` 保留原有优先级。`DSH_OXLINT_BATCHED=0` 会禁用自动分批。除非显式请求分批，否则 CI 和暂存文件 Lint 仍以单进程执行。

`run-gates` 让 CLI 帮助生成器每次只运行一个子进程；直接执行 `pnpm run verify-cli-help` 时使用独立运行的 worker 预算。`DSH_CLI_HELP_CONCURRENCY` 可用正整数覆盖该子进程上限，并在启动前校验。每次调用仍使用独立的 `MISI_HOME` 与 `DSH_AGENTS_HOME`，超时限制仍为 30 秒。

<a id="ci-gates"></a>

### CI 门禁

[CI 工作流](../.github/workflows/ci.yml) 检查拉取请求、master 推送和手动运行。Linux 构建 Host、检查类型及包策略并构建文档站点。Windows 构建和测试 WinUI x64、检查 RPC 一致性并启动 Host 执行 RPC 冒烟测试。

手动运行的 [WinUI 打包工作流](../.github/workflows/winui-package.yml) 准备运行时并上传未签名的 x64 安装程序及 SHA-256 记录。[签名构建](../apps/desktop-winui/windows-signing/README.zh.md)需要本地硬件令牌。

### 日常命令

根目录的[贡献者说明](../AGENTS.md#commands)概述常用命令，[`package.json`](../package.json) 与 [scripts/run-gates.ts](../scripts/run-gates.ts) 则负责当前脚本和门禁清单。请选择覆盖变更表面的最小检查集。文档变更使用 `pnpm run doc-sync`；包公开行为变更还需更新所属 README 或 JSDoc，而基于构建产物的检查需要先运行 `pnpm run build`。

`pnpm run test:bench:memory 8g`（或 `4g`）独立于 `test:bench` 运行内存压力基准：在 Linux 上，它会构建 CI 基准产物，并在无 swap 的 cgroup v2 作用域内重跑 session-corpus、session-open 与 long-session 浏览器基准；在 Windows x64 上，它会在受限的 Job 内重跑预构建的 CLI 与基准 Worker 场景。两条路径都会校验所模拟机器的内存上限，并报告实测峰值。

### 规划并执行本地检查

使用 `dev:describe` 查找工作区包声明的依赖、消费方、文档、编译器配置与候选测试。`dev:plan` 只报告建议的检查，不执行检查；`dev:check` 重新计算计划，并通过现有调度器运行选中的检查。规划与检查都要求显式传入 `--base`；可选的 `--head` 指定已提交改动的比较终点。`dev:check` 拒绝执行解析结果与当前 checkout 的 `HEAD` 不同的 head；`dev:plan` 则可以检查其他 ref，提供参考性的比较。已暂存、未暂存和未跟踪路径始终来自当前 worktree。

```sh
pnpm --silent dev:describe @deepseek-ai/dsh-tools --json
pnpm --silent dev:plan --base origin/master --json
pnpm --silent dev:check --base origin/master --json
```

省略 `--json` 时输出文本。使用 `--json` 时，`--silent` 抑制 pnpm 的脚本提示，使 stdout 只包含带版本的 JSON 报告；检查进度与子进程输出写入 stderr。`dev:check` 分别报告 `automaticStatus` 与 `reviewRequired`。退出状态为零只说明选中的自动检查通过；手工测试选择、构建产物证据、平台检查及其他未解决事项仍列在计划中。

选中的单元检查先准备宿主 addon 与 Windows 进程 addon，再通过 Node 将选中的文件路径直接传给 Vitest。在其他宿主上，Windows 准备步骤会报告未请求构建产物。准备失败会阻止选中的测试执行。准备脚本缺失时，计划会保留该审查事项，且无法选择这些测试。

影响分析沿当前 pnpm 工作区声明中的具名 dependency、peer、optional 与 development 关系传播。它不重建所选提交的包依赖图，也不完整推导动态插件组合或生成关系。包声明变化、路径删除、环境声明、生成器、配置及未知路径会使计划保守扩大；包声明被删除或重命名时，还会将包清单标记为不完整。Git 忽略的文件不在范围内。将检查结果作为证据前，请审阅列出的理由与限制。包内测试引用只是候选入口，不证明所有测试层级或平台均已执行。

### Profile 运行

从源码 checkout 运行这些演示前，请单独执行仓库构建：

```sh
pnpm run build
```

单次运行的 Headless coding agent 需要环境变量或仓库根目录 `.env` 中的 `DEEPSEEK_API_KEY`：

```sh
pnpm misi --profile headless "summarize this workspace"
```

PTC mode 演示启用代码式工具展示，并运行同一个 headless profile：

```sh
pnpm run demo:ptc -- "summarize this workspace"
```

### 应用命令

Web 与 Desktop 共用同一对命令。`start:*` 启动上一次 `pnpm run build` 或 `build:artifacts` 的产物；`dev:*` 先执行 `build:artifacts` 再启动。Web 还会在源码修改时持续重建 client bundle，因为它的 Host 从源码运行，而浏览器加载的是构建产物：

```sh
pnpm run start:web       # serve built Web artifacts through the source launcher (the same launch as pnpm misi web)
pnpm run dev:web         # build, serve, and rebuild Web client bundles on source edits
pnpm run start:desktop   # launch built Desktop artifacts
pnpm run dev:desktop     # build, then launch Desktop
```

Web 命令后面的参数会传给 `misi web`，例如 `pnpm run dev:web --no-open --port 3081`；`dev:web` 还接受 `--skip-build` 复用现有产物树，以及 `--no-serve` 只运行重建 watcher、配合别处启动的服务器。要测试 Client 包隔离，每个 Loader 条目传一次 `--isolate <entry-id>[:mode]`。只写条目 id 时使用 `script`；`--isolate=ui-schedule:style` 仅限制样式作用域，`scriptandstyle` 同时启用脚本和样式隔离。临时 overlay 作为最后一个 `--patch` 传入；找不到条目时会记录 `patch: entry "<id>" not found`，不应用该补丁。Web 与 Desktop 命令都使用正常的 Harness home；[Desktop README](../apps/desktop-winui/README.zh.md) 说明 Desktop 何时继续使用本地开发 home。根目录 `Makefile` 以 `make web`、`make dev-web`、`make desktop`、`make dev-desktop` 和 `make build` 命名同一套命令；`ARGS='--no-open'` 用于转发参数。

`pnpm misi`、`start:web` 和 `dev:web` 以 `--heapsnapshot-near-heap-limit=1` 和 `--report-on-fatalerror` 启动源码启动器。进程耗尽 V8 堆时，会在堆接近上限时写入一个 `Heap.*.heapsnapshot`，并在中止时写入一份 `report.*.json` 诊断报告；两者都位于仓库根目录，并已被 Git 忽略。为数 GB 的堆写入快照会阻塞进程数十秒，需要堆之外的空闲内存，占用的磁盘空间与堆大小相当；可在 Chrome DevTools 的 Memory 面板中打开。两个文件都包含进程内存，其中有 `DEEPSEEK_API_KEY` 等凭据和会话内容，因此只应保存在可信机器上，不要附加到 Issue 或聊天中。

### TODO 标记

请使用以下三种注释标签之一标记代码中的已知问题，按紧急程度排序：

- `FIXME`：应当阻塞新版本发布的问题。除非评审者明确同意该更改可以合并，否则发布版本不应包含未解决的 `FIXME`；
- `TODO`：应当尽快修复的问题，等资源到位即可处理；
- `XXX`：也许某天会修复的问题，优先级最低，不作承诺。

请选择与紧急程度匹配的标签，让浏览代码的人一眼分清「发布阻塞」和「有空再说」。

<a id="documenting-types-verbatim-ts-type-equiv"></a>

### 逐字记录类型定义（`ts type-equiv`）

[子系统](subsystems/README.zh.md)页面会把与源码等价的声明及其原始 JSDoc 一并粘贴，让读者看到确切类型定义和源码约定。为防止粘贴内容在源码变化时漂移，请将其围栏为 ` ```ts type-equiv `（而不是 ` ```ts `），并在 `scripts/type-equiv.manifest.json` 中登记它镜像的源文件和符号：

```json
{ "doc": "docs/subsystems/session.md", "symbol": "SessionEvent", "source": "packages/core/session/src/types.ts" }
```

`pnpm run verify-type-equiv`（`doc-sync` 的一环）随后通过 TypeScript 解析器从源码提取该符号的声明及其附带的 JSDoc，并断言代码块同时匹配两者。对于不应把实现体写进目录的类，请使用 ` ```ts public-api ` 并设置 `"projection": "public-api"`；门禁检查的投影会保留公共字段、构造函数、访问器、方法以及类和成员的原始 JSDoc，同时省略实现体和私有或受保护成员。比对会忽略空白和非 JSDoc 注释，但要求保留每条原始 JSDoc（包括成员文档），让读者同时看到源码约定和确切类型定义。该门禁按文档、符号和投影，在主块与 manifest 条目之间强制 1:1 对应；只有当配对 `.zh.md` 块的完整受跟踪围栏序列与其无后缀兄弟文件按字节一致且顺序相同时，才会复用后者的条目。`doc-typecheck` 对可编译围栏应用同一派生规则，同时跳过两种源码等价围栏的编译，并将其排除在 opt-out 比例的计算之外。版本目录早于根包版本的升级指南已冻结，其中的示例不参与当前 API 的编译检查。当你改动一个已记录的类型声明或其 JSDoc 时，门禁会失败直到你更新粘贴内容；当你增删一个主块时，请在同一个变更里更新 manifest。
