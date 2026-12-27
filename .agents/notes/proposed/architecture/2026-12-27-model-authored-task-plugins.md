# Agent Note: One Misi agent with model-authored task plugins

Status: proposed

English | [中文](2026-12-27-model-authored-task-plugins.zh.md)

## Problem

For a build repair, Misi selects an agent preset at session creation, either by default or by user choice. Only the first build reveals the volume of logs, which diagnostics repeat and what the next build needs to retain. The user has little information to make that choice at session creation.

Distributing a general plugin to every user makes its author account for runtime versions, operating systems, dependencies, permissions and UI differences. Installing a log analyzer for ten calls as a Host package in a profile can change the environment of other sessions. Users then have to manage the origin, upgrades and removal of that plugin.

Misi needs to let the model choose capabilities after seeing task data, correct them during the same task and withdraw their registrations at the end. The measures of improvement are the outcome and total cost of the user’s task.

## Proposal

**Offer one entry point for new sessions.** Misi keeps Cordis for internal composition and phases out discovery, installation and compatibility support for third-party executable plugins. The user supplies a goal and permissions. The model starts with a few primitives, discovers and combines capabilities, and writes plugins on demand. The host decides which registrations take effect and owns independent verification, replacement and cleanup.

A **task plugin** is a versioned implementation and declaration submitted by the model for one task. The declaration describes dependencies, exports, requested permissions and examples for verification. The host turns the declaration into a Cordis plugin and runs the model code in a confined executor. A task can have several interdependent plugins. The model can replace one implementation in the middle of the task.

**Self-configuration** lets the model select tools, program bindings, data processing and interactions for a task. **Self-improvement** requires a new implementation to pass a comparison on independent inputs and sustain its gains in subsequent use. The model changes its working environment. The model provider owns the weights. The host controls authorization policy, the log writer and evaluation.

The first delivery targets new Web and Desktop sessions. Interface names, states, lifetimes and migration order below are proposed design choices.

Reading guide · [Presets](#baseline) · [Components and skill](#components) · [Model interface](#operations) · [Replacement](#replace) · [Build example](#example) · [Migration](#migration) · [Acceptance](#acceptance)

<a id="baseline"></a>
## Current code and design constraints

### How the four presets combine

The [Web bundle](../../../../packages/bundle/web-app/package.json) declares four presets and its [patch](../../../../packages/bundle/web-app/cordis.patch.yml) sets `standard` as the default. [Desktop](../../../../apps/desktop/README.md) runs the Web application. The proposed consolidation applies to session presets. Launch profiles select the application and host services. Permissions, plan mode and team collaboration each have their own state.

| Preset and evidence | Current implementation | Role in the unified session |
| --- | --- | --- |
| [Minimal `minimal`](../../../../packages/bundle/web-app/presets/minimal.patch.yml) | Short complete prompt, platform-specific persistent terminal, `read_image` and basic context compaction | Bound first-step cost. Preserve project instructions, permission context and discovery so `complete: true` cannot suppress essential guidance |
| [Standard `standard`](../../../../packages/bundle/web-app/presets/standard.patch.yml) | File, search, memory, workflow, delegation and interaction tools | Supply on-demand primitives and result handling |
| [Programmatic calls `ptc`](../../../../packages/bundle/web-app/presets/ptc.patch.yml) | Selects the PTC root registry and exposes bindings through `run_code` | Offer a named program entry alongside native tools with an explicit subset of bindings |
| [Creator `cordis`](../../../../packages/bundle/web-app/presets/cordis.patch.yml) | Guidance for customizing the harness, runtime inspection and plugin authoring knowledge | Offer extensibility through an on-demand skill and a controlled task plugin interface |

### Available mechanisms and gaps

| Code evidence | Current behavior | Design implication |
| --- | --- | --- |
| [Native root](../../../../packages/core/tool-registry-native/src/index.ts) and [on-demand declarations](../../../../packages/core/tool-registry-native/src/on-demand.ts) | `onDemand` defaults off. When enabled, `load_tools` loads by name and `auto` can match user text. Tools without loading metadata remain eager | Enable selective declarations explicitly and inspect the actual first-step tools and prompt |
| [Tool step](../../../../packages/core/tools/src/step.ts), [request preparation](../../../../packages/core/agent-loop/src/input/index.ts) and [program bindings](../../../../packages/core/tool-registry-ptc/src/index.ts) | `ToolStep` captures declarations before `agent/pre-step`. Direct calls and pinned program bindings check definition identity | Publish changes before the next capture. Withdrawal fails pending dispatches of the old definition with `UNKNOWN_TOOL` |
| [Inspection tool](../../../../packages/extensions/tool-cordis/src/index.ts) and [providers](../../../../packages/extensions/cordis-host-runner/src/inspect-providers.ts) | `cordis_inspect` supports read-only discovery. `Tool.listTools` uses `getAll` to read scoped entries | Distinguish discoverability, declaration for this step and permission to execute this call |
| [Plugin management tool](../../../../packages/boot/plugin-manager/src/tools.ts) and [service](../../../../packages/boot/plugin-manager/README.md) | `plugin_manager` changes a whole profile. Installed Host code runs inside the host process | Give task plugins their own operations and deny profile writes and package installation |
| [Definition registry](../../../../packages/extensions/cordis-host-runner/src/registry.ts), [runner](../../../../packages/extensions/cordis-host-runner/src/index.ts) and [mounting code](../../../../packages/extensions/cordis-host-runner/src/lifecycle.ts) | Sessions own definitions. `requireGroup()` creates a shared group on `rootCtx` and `startHostHalf` mounts via `group.ctx.plugin`. Definitions live in process memory | Reuse distinct identities for plugins, versions and runs. Scope actual registrations and event routing at publication |

The [composition tests](../../../../packages/extensions/cordis-host-runner/tests/composition.spec.ts) exercise late providers, withdrawal and restoration of tools. The [versioning tests](../../../../packages/extensions/cordis-host-runner/tests/versioning.spec.ts) establish a counterexample. `startFresh` retracts the old run first. If the new version fails to start, `currentPackageId` still identifies the old package while `activeRun` is empty. Explicitly rerunning that package restores service. Both suites passed in this checkout.

The [Web preset tests](../../../../apps/cli/tests/web-agent-presets.e2e.ts) exposed two baseline discrepancies on Windows. The terminal was `pwsh` while some assertions expect `bash`. The Creator assertion also expects `edit` while the tool list offers `apply_patch`. [Pathfinder](../../../../packages/skill/skill-pack-pathfinder/src/index.ts) defaults to manual invocation, and the [model catalog](../../../../packages/skill/tool-skill/src/input/catalog.ts) filters by `isModelInvocable`. Migration comparisons need distinct observations of platform tools, registered skills and the catalog the model actually receives.

<a id="components"></a>
## Components and call paths

The diagram introduces two proposed host services, `TaskPluginService` and `TaskExecutor`. The model submits code and data. The host owns the Cordis context, registration handles and permission checks. Access to external resources from task plugins comes later. The first version processes explicit input only.

```mermaid
flowchart TB
    User["User"] --> Agent["Agent / ToolStep"]
    Agent --> Native["Native root"]
    Native --> Load["load_tools / skill / cordis_inspect"]
    Native --> Direct["Native tools"]
    Native --> PTC["Named PTC entry"]
    Native --> Manage["task_plugin"]
    Native --> Published["Task tools"]
    Manage --> Owner["TaskPluginService"]
    Owner --> Graph["Private Cordis graph"]
    Graph -->|publish| Published
    Published --> Exec["TaskExecutor"]
    Exec -->|scoped requests| Policy["Tool policy and approval"]
    Direct --> Policy
    PTC -->|explicit bindings| Policy
    Policy --> Resources["FS / terminal / MCP / A2UI"]
    Owner --> Log["Session log"]
    Policy --> Log
    Log --> Projection["Session projection"]
```

### Single entry point and discovery

1. New sessions use one built-in preset, provisionally named `adaptive`. The first step includes project constraints, current permissions, a platform terminal, basic file and image reads, `skill` and `load_tools`. List editing, search, PTC, network, delegation, workflows, UI and task plugin management by purpose in the loadable catalog. Automatic matches may declare tools early. Execution still checks current permissions.
2. The [native root and program entry composition](../../implemented/architecture/2026-11-19-composable-tool-registries.md) lets the host use `ctx.tools.include()` to add a named `PtcToolRegistry`. Add on-demand declaration and binding descriptions to that entry. Reserve `mountRoot()` for the legacy PTC preset so the unified entry avoids a prompt that mandates `run_code` as the only tool. Pin the program’s tool subset during step assembly. Exclude recursive program dispatch and management of its own versions.
3. Add a read-only task view to `cordis_inspect` with available interface versions, input and output schemas, permission requirements, run health, missing dependencies and a cursor. Return names and purposes first, then types and examples for an exact query. Search large catalogs on demand and bound each response.
4. Publish verified task tools in the next step’s declarations. Remove them from the callable set synchronously when the task closes or permissions are withdrawn. Tool definitions own their descriptions. The skill holds detailed authoring guidance. Count the catalog, project instructions and tool descriptions in the full first-request budget. See the [tool reachability and disclosure proposal](2026-11-18-tool-reachability-and-initial-disclosure.md).

### Implementation ownership

| Location | Responsibility |
| --- | --- |
| [Web presets](../../../../packages/bundle/web-app/README.md) and [preset registry](../../../../packages/preset/agent-preset-registry/src/index.ts) | Compose the unified capability set and resolve old preset identities. Tasks share preset definitions and allocate state per live agent |
| `TaskPluginService` in the [extensions group](../../../../packages/extensions/README.md) | Declare the management API and implement versions, dependency graphs, trials, publication, rollback and cleanup. The `task_plugin` tool and session controls call the same service |
| `TaskExecutor` and the [program runtime](../../../../packages/ptc-runtime/ptc-runtime-node/README.md) | Define confined requests, results and cancellation. Reuse process management, output budgets and binding transport. Choose an execution backend that enforces the required isolation |
| [Scopes](../../../../packages/core/scope/README.md) and [tool registry](../../../../packages/core/tools/README.md) | Expose task tools to the designated agent with definition identity, policy, approval, cancellation and result logging |
| [Session projections](../../../../packages/session/session-projection/README.md) and [plugin UI](../../../../packages/extensions/ui-cordis/README.md) | Record and show the versions, effects, failures and cleanup outcomes for the task. The management service supplies live health |

Compose new behavior through plugins, services and lifecycle events. `ctx.effect()` owns registrations and their disposers. `ctx.on()` owns listeners. Waterfall listeners call `next()` when delegating. Services react to events so the main loop needs neither polling nor specialized branches.

### Authoring knowledge for the model

Ship a model-invocable `task-plugins` skill. The [existing development guide](../../../../packages/preset/agent-preset/skills/dsh-doc/SKILL.md) focuses on installed versions and profile bundles. The new skill’s first page covers capability choice, discovery, permissions and exit conditions. Read exact interfaces from the running host so the prompt cannot accumulate an obsolete API inventory.

| Observed need | Preferred action |
| --- | --- |
| An existing tool or MCP connection can perform one operation | Discover and load it. The [MCP manager](../../../../packages/mcp/mcp-manager/README.md) owns connections, reconnection and credential references |
| One batch or temporary transformation | Combine authorized tools with PTC and return the necessary result |
| Repeated calls require the same validation, a stable interface or state across steps | Define a task plugin with expected outputs and failure examples |
| A component needs event subscriptions, a service for another component or interaction state | Declare dependencies, event scope, resource ownership and cleanup conditions |
| Verification keeps failing, gains cannot cover creation cost or a dependency is unavailable | Stop iterating, return to primitives and identify which results remain reliable |

Provide on-demand references for a minimal implementation, interface discovery, composition, verification and updates, and recovery. Each reference includes a working example and a failing example. The model can regenerate an implementation against local interfaces. Skills, project files, tool outputs and shared examples supply information. Host policy grants execution authority.

An example opening for the authoring skill follows.

> Check available tools first. When repeated operations have stable inputs and outputs or several steps need a shared service, state the problem and give an example that could fail. Read local interfaces and request minimal permissions for the candidate. Verify before activation. If an update fails, inspect the live version before continuing. Release components when the task finishes.

## Task ownership and spatial composition

### Visibility and execution

The first version gives an executable task a default lifetime of one session turn. A turn can span many model requests, tool calls and replacements. At the first definition the host mints a `taskId` bound to the session, live agent instance and turn. Further instructions in the same turn share that task. A later turn can reuse a saved definition after checking the environment and creating a fresh run. Longer tasks can later have an explicit goal or workflow owner that releases them on completion, cancellation or expiry.

| Identity | Issuer and purpose |
| --- | --- |
| `taskId` | Host-issued ownership identifier. Management requests resolve the current task from the calling context |
| `pluginId` | Host-issued logical component identity spanning revisions within one task |
| `packageId` | Identifies an immutable declaration, implementation and content digest. An edit creates a new version |
| `pluginRunId` | Fresh for each trial, activation or rollback, so late messages can be distinguished from current work |
| `revision` | Host-incremented publication sequence for comparing and swapping the active registrations and dependencies as a group |

Reuse existing branded identifiers across packages and distinguish new identifiers by purpose. The model supplies a name and purpose. The host issues identities and resolves authority from the actual caller. A recreated instance with the same session ID still needs a new binding.

### Composing several plugins

Each task owns an isolated Cordis service realm and a private registry. The host creates a fiber for each component, expresses dependencies through `provide` and `inject`, and publishes only ready tools and permitted events. Match services by name, version and input and output schemas. Reject duplicate providers in a realm, reserved name overrides, incompatible interfaces and required dependency cycles.

A declared but temporarily absent provider puts its consumers in a waiting state. The host reports missing dependencies so the model can supply them in a later step. On provider withdrawal, immediately hide affected tools, stop consumers in dependency order and then release the provider. Revalidate the affected subgraph when the provider returns. Independent plugins can keep running.

[Scope inheritance](../../../../packages/core/scope/src/index.ts) lets descendants see ancestor contributions. Check the exact task and agent at `get`, `getAll`, event routing and dispatch. Return an empty unscoped view and deny calls without an owner. Adapt [per-agent tool selection](../../../../packages/core/tools/src/agent-tools.ts) with a stricter unscoped view. Subagents, forks and parallel sessions start independently. Explicit delegation transfers declarations and filtered inputs, with permissions rebound at the destination.

<a id="operations"></a>
## Model interface and verification

Alongside `skill`, `load_tools` and `cordis_inspect`, add one on-demand `task_plugin` tool. Discriminate operations by `action`. The host obtains the agent, call identity and cancellation signal from `ToolExecution`. Published task tools use ordinary tool dispatch.

| Operation | Input | Observable result |
| --- | --- | --- |
| `list` / `inspect` | Optional plugin identity and cursor | Available and candidate versions, dependencies, grants, health and latest evaluation summary |
| `define` | Purpose, declaration, source or a task-local source reference, and examples. Edits include `pluginId` and base version | After validation, return immutable `packageId` and missing dependencies. Store only the definition |
| `verify` | Candidate package and input references | Check syntax, dependencies, permissions, output and resource use privately. Return passes, disclosable failing examples and verification identity |
| `activate` | Candidate, verification identity and expected `revision` | Use one commit operation for initial installation and replacement. Return the effective version, run identity, publication sequence and earliest visible step |
| `rollback` | Target old package and expected `revision` | Recheck authorization and dependencies, revalidate as required and publish the old implementation under a fresh run identity and report callability |
| `stop` / `dispose` | Plugin and expected run identity | `stop` ends the run and retains the definition. `dispose` also releases task definitions and temporary resources. Historical receipts follow session retention |

This design example shows a first implementation for repeated build diagnostics. The host constructs a tool schema from the declaration. The confined executor receives only explicit input.

```json
{
  "action": "define",
  "name": "build_diagnostics",
  "purpose": "Group repeated errors within one build",
  "requires": [],
  "permissions": [],
  "exports": [{
    "kind": "tool",
    "name": "group_errors",
    "input": {
      "type": "object",
      "required": ["lines"],
      "properties": { "lines": { "type": "array", "items": { "type": "string" } } }
    },
    "output": { "type": "array", "items": { "type": "string" } }
  }],
  "source": "export function group_errors({ lines }) { return [...new Set(lines)] }",
  "examples": [{ "input": { "lines": ["a", "a", "b"] }, "expected": ["a", "b"] }]
}
```

Model-supplied examples support quick debugging. The host fixes additional cases, budgets and pass criteria before evaluation. Bind the receipt to the package digest, dependency versions, interfaces, environment, permission snapshot and evaluation set revision. A change invalidates it. First publication requires deterministic examples to pass, valid output, reclaimable resources and sufficient authority. A performance claim also requires a matched comparison.

<a id="replace"></a>
## Mid-task improvement and temporal composition

### Replacement protocol

A plugin can have several immutable versions. Each logical component exposes at most one run to the task. Pending verification, ready, running, waiting for dependencies, stopped and failed are queryable states. The management service reports the last successful version, currently callable version, candidate and cleanup outcome separately.

```mermaid
sequenceDiagram
    participant A as Agent
    participant H as TaskPluginService
    participant V1 as Active v1
    participant V2 as Private v2
    A->>H: define + verify v2
    H->>V2: Prepare with recorded inputs
    V2-->>H: Results and resource usage
    alt Validation or readiness fails
        H->>V2: Dispose candidate
        H-->>A: Failure and v1 health
    else Checks pass
        H-->>A: Verification receipt
        A->>H: activate v2 at revision r
        H->>H: Recheck owner, grants and r
        H->>H: Publish graph at r+1
        H-->>A: Next step sees v2
        H->>V1: Drain accepted calls and dispose
    end
```

1. **Prepare.** Build the candidate and affected consumers in a separate realm. Check interfaces and dependencies. Candidates may read fixed inputs or host test doubles. Block real writes, tool publication and live events. The old version keeps serving.
2. **Commit.** Serialize mutations per task. After the last asynchronous wait before publication, recheck ownership, cancellation, grants, verification receipt and `revision`. Swap tools, service routing and subscriptions together through one immutable registration view. On pre-commit failure release the candidate. Return a conflict with the actual sequence for a stale revision so the model can inspect again.
3. **Dispatch.** Give changed tools new definitions and retain unaffected definitions. Dispatched calls retain the old run and its dependencies through settlement. Pending calls from an old step cannot enter the new version. Program bindings follow the same rule. Management mutations run exclusively. Later calls in the same batch can still use only definitions declared for that step.
4. **Clean up.** Close admission to the old version. Await in-flight calls and consumer cleanup, then close dependencies, terminate processes and verify exit. Quarantine residual resources on failure, report new-version availability and cleanup errors, and block conflicting reuse. See the [cleanup proposal](2026-10-09-cordis-cleanup-dependency-lifetimes.md) for dependency lifetimes.

Automatic replacement initially covers stateless, read-only implementations that can coexist. Reject live replacement of exclusive devices, outstanding external writes and mutable state. Later support requires suspended admission, drainage, versioned snapshot export and validation, recovery and a single writer. Use a host sequence to cut over subscriptions so only one effective version receives each input.

### Failure, retry and exit

Duplicate requests with the same call identity and arguments join an in-flight operation or return its settled result. Reject reuse with different arguments. Bound the operation record per task. Inspect current state once a retry falls outside the known window. Late execution results, UI actions and approvals must match task, run and operation identities.

| Failure | Host action | Result for the model or user |
| --- | --- | --- |
| Syntax, example, dependency or startup failure | Release the candidate and check incumbent health | Failed stage, actionable cause, missing dependencies and available version |
| Crash after publication | Stop admission. If grants and dependencies still hold, relaunch the last verified version and probe it | Report the callable version. On failed recovery disable affected tools and keep primitives available |
| Revocation, cancellation or budget exhaustion | Immediately withdraw entries, abort queued and running work, await acknowledgement and clean up | Report completed, cancelled and uncertain effects. Prohibit automatic repetition of external writes |
| Session recording failure or uncertain commit | Suspend affected entries and reconcile by operation identity and durable records. Disable on unresolved outcome | Give the last confirmed state and a way to recheck. Keep manual stop available |

Use `HarnessError` with distinct codes and causes. Preserve the existing identities of cancellations, approval denials and unavailable tools. Diagnostics name the operation, candidate, live run and safe next action. Localize the UI. Unloading reverses managed registrations and resources only. Report files written, requests sent and costs incurred individually.

The [turn lifecycle](../../../../packages/core/agent-loop/src/agent.ts) calls `agent/turn-stopping` during normal stopping. Cancellation and errors also reach the `turn/end` finalization path. Use `session/event` to observe `turn/end`, revoke admission synchronously and retain the cleanup promise with its owner. Await it before allocating conflicting resources in a later turn. Agent disposal and host shutdown share the idempotent cleanup path.

## Permissions and execution environment

The [dynamic runner](../../../../packages/extensions/cordis-host-runner/src/sandbox.ts) uses `node:vm` in process. The [Windows ACL backend](../../../../packages/sandbox/sandbox-windows-acl/README.md) constrains writes and needs additional controls for reads and network access. The [PTC executor](../../../../packages/ptc-runtime/ptc-runtime-node/README.md) also distinguishes language API restrictions from OS enforcement. Direct access to the current dynamic runner could expose resources beyond a task declaration.

**Pure data transformation is the first execution target.** The host sends filtered input to a terminable, separate process. The backend must isolate host memory and restrict environment variables, file reads and writes, network access, subprocesses and inherited handles. Expose only a bounded communication channel. Test enforcement on Windows first and record backend capabilities. If required controls are missing, report execution as unavailable. The model can continue with already authorized tools.

Route later effects through host mediation. Effective authority is the intersection of session policy, task grants, plugin declaration and target tool constraints. Check call, arguments, resolved target, run generation and cancellation each time. Use [one-shot approval](../../../../packages/interaction/user-approval/README.md) when required, scoped to that version and action. Model code receives limited bindings. Credentials, raw `ctx`, profile configuration, authorization services and log writes stay with the host.

Validated Cordis configuration limits simultaneous components, dependency depth, candidates, source and I/O sizes, elapsed time, memory, concurrency and cumulative calls. Nested calls share the remaining parent budget. Invalidate bindings on workspace, permission or execution backend changes. The host handles stop requests independently of model or worker responsiveness.

## Session history, recovery and reuse

### History and live state

Follow the [request reconstruction rule](../../../../docs/architecture.md). Log ordinary management inputs and outcomes in `tool/call` and `tool/result`. Keep actual tool declarations in `request/header` and prompt changes in `system/message`. Deliver additional model-visible diagnostics through logged context messages carrying their source and execution version. Log summaries, filtered results and user actions must be reconstructible from the data available at the time.

Introduce a `task-plugin/state` session event owned by the extension service. Each transition records the complete resulting task view, including task and plugin identities, publication sequence, version references, dependencies, evaluation outcome, last observed run state and cleanup results. Store large source and examples by access-controlled immutable content references. Commit content before its reference. Exclude credentials, process handles, approval tokens and live connections from this view.

Record preparation intent and await `session/flush` through [session persistence](../../../../packages/session/session-persistence/README.md). Close affected admission, swap views and record the outcome. Confirm persistence again before reopening admission and returning success. Mark interrupted operations on recovery if the process exited between records. A recorded successful run establishes past availability. Current availability also requires a live instance and valid authorization.

Await [projection registration](../../../../packages/session/session-projection/README.md) during service initialization and keep its handle private. A synchronous deterministic projection retains the current task and bounded latest outcomes. Read history details through explicit pages. Full replay and checkpoint plus suffix replay must agree. Replay cannot execute plugin code, invoke tools again or repeat external requests.

Resume, fork and cross-device reads start with a historical view. To execute again, retrieve source, check its digest, match runtime interfaces, obtain current authority and revalidate. If source is missing or incompatible, retain historical results and diagnostics and allow regeneration. A fork reads history at its inherited cut and creates its own task identity.

### How capabilities accumulate

| Lifetime | Retained material | Reuse |
| --- | --- | --- |
| One call | PTC program and existing call records | Release temporary run resources after processing |
| Current task | Definitions, verified versions, live services and listeners | Reuse across steps in the turn and clean up at the end |
| Workspace | Purpose, interfaces, reference implementation, examples, conditions and measurements selected for saving by the user | Retrieve by project and environment, rebind and verify |
| Across projects | Optional general method, redacted examples and acceptance requirements | User chooses whether to share. Recipients regenerate or validate against local interfaces |

Execution resources expire with the task by default. Source, logs and result references retained for a session follow its access, retention and deletion policies. Workspace storage has explicit save, inspect, revoke and delete controls. Remove unreferenced copies when reuse ends. Session references remain subject to their original owner.

A unit for future sharing contains a purpose, input and output requirements, dependencies, counterexamples, acceptance criteria and optional reference code. The recipient discovers local interfaces, matches services and grants, generates or adapts the implementation and runs the same acceptance inputs. For example, the same diagnostic grouping rules can accommodate PowerShell and Bash output. Shared material carries no installation commands, live grants or automatic startup hooks.

<a id="example"></a>
## Evolution of one task

The user asks Misi to fix a failing Windows build. The host retains the exit code and a reference to the complete log for each build. The model can inspect original lines. The following scenario defines an experiment for the proposed product.

1. The first build produces repeated diagnostics. Use one PTC program to count them. If that solves the task, finish immediately.
2. Repeated builds still need deduplication. Submit `group_errors` from the example. The host verifies and publishes it. Version one merges identical lines only.
3. Parallel builds prefix the same error with different job identifiers. Version two strips only recognized build job prefixes. Group by file path, position, diagnostic code and message, retaining the first original line.
4. The host checks two held-out cases. Different job prefixes for the same error must merge. Identically named files in different directories with the same code must stay distinct. Reject the switch and continue using version one if the second diagnostic disappears.
5. After verification the next step uses version two. For source navigation, add a service returning line numbers and original references while preserving the string array tool interface. Later use [A2UI](../../../../packages/interaction/tool-a2ui/README.md) to show differences by file. Validate actions against the run identity and make stale controls read-only.
6. Rerun the build and relevant tests for final acceptance. Check the raw exit code and targeted errors. A shorter summary measures output size alone. Release the plugin at task end and let the user inspect the original evidence.

For background builds, subscribe to `output` and `settled` through [job events](../../../../packages/jobs/jobs/src/types.ts). Session-filtered subscriptions also include unowned jobs. Check the exact owner and permitted job id separately. Use an independent cursor with `readAt`. When `lossy` is true, retrieve missing data from the retained log. If retrieval fails, mark the gap and suspend completeness judgments.

<a id="migration"></a>
## Product entry points and migration

### What the user sees

New sessions open directly on the task. An in-session list shows why the model created a plugin, the current version, dependencies, permissions, run state, verification and resource use. Users can inspect source, stop, roll back or save. Cards distinguish verified candidates, live publications, pending cleanup and stopped runs. Callers without a UI receive the same structured receipts.

### Phasing out third-party plugin support

| Entry point | Target and migration action |
| --- | --- |
| [Preset settings](../../../../packages/client/ui-agent-preset/README.md) and session creation | Retire the four-way selector and preset editor for new sessions. Explain migration of saved defaults. Resume old records through compatibility definitions |
| [Plugin market](../../../../packages/client/ui-plugin-market/README.md) and [plugin manager UI](../../../../packages/client/ui-plugin-manager/README.md) | Retire external discovery, downloads, installation and version exemptions. Ship and configure optional built-ins with the product. Provide a migration view of old dependencies, reasons for deactivation and export locations |
| [Command line](../../../../apps/cli/src/plugin.ts), [management service](../../../../packages/boot/plugin-manager/src/index.ts) and [boot resolution](../../../../packages/boot/app-boot/src/profile-resolution/resolver.ts) | Remove installation tools from product composition. Apply one source policy to commands, remote management, patches and startup. Check the shipped inventory and resolved origin before evaluating executable configuration or importing modules |
| [Development guide](../../../../packages/preset/agent-preset/skills/dsh-doc/SKILL.md), skills and MCP | Direct task authoring to `task-plugins`. Retain knowledge loading and configured external connections. MCP calls continue under their own authorization rules |

Inventory profile manifests, selected bundles, patches, embedded expressions, additional loading paths and preset references statically. Identify built-ins by their exact published origins and accept validated data configuration only. Quarantine uncertain external entries with a visible reason. Retain original files and lockfiles for export and retry. If a required built-in cannot resolve, stop the affected startup path and identify the repair location.

### Historical sessions

The [preset projection](../../../../packages/preset/agent-preset-registry/src/session.ts) combines the creation record with `agent-preset/selected`. The registry locks selection after the first turn. Retain internal compatibility definitions for `minimal`, `standard`, `ptc` and `cordis` to resolve existing records and their inheritance chains. Restore the previous tool presentation and mark retired external capabilities as unavailable. Users may start a unified session from history. Record its new identity and declarations.

Keep history and export available for unknown custom presets. List missing pieces before resuming execution and offer migration into a unified session. Cross-entry resume respects caller constraints on presets, workspace and permissions. Cover legacy identity resolution, noninteractive approval and failure receipts separately for [headless](../../../../packages/bundle/headless/README.md) and SDK entry points.

Before implementation review new events, checkpoints and old readers against the [session format status](../../../../docs/session-format-status.md) and [persistence type review](../../../../docs/cookbook/reviewing-persistence-type-changes.md). Choose versioning based on safe interpretation and preserve committed generations. Ship upgrade guides, recorded-session snapshots and affected SDK expectations with externally visible breaking changes.

## Delivery sequence

| Phase | Deliverable | Condition for proceeding |
| --- | --- | --- |
| 0 · Baseline | Capture four-preset requests, declarations, skill catalogs and old sessions on Windows and other supported platforms | Account for differences between configuration, registrations and model requests. Record outcomes and costs |
| 1 · Unified entry | Internally enable the unified preset, on-demand tools, named PTC entry, read-only discovery and old identity compatibility | Simple tasks finish directly, complex tasks discover required tools and compatible history resumes |
| 2 · Minimal task plugins | Host service, confined executor, authoring skill, version management, receipts and session view | The model can create, verify, invoke, revise, roll back and release one pure tool. Isolation and cancellation tests pass |
| 3 · Multiple components | In-task services, read-only subscriptions, filtered context and A2UI interactions | Verify dependency recovery, cleanup, page disconnect and request replay. Review external writes separately |
| 4 · Product transition | Default new sessions to the unified preset, migrate configuration and close third-party distribution paths | Desktop, Web, boot, command line and remote entry points enforce the same policy. Migration is retryable |
| 5 · Longer-term improvement | Retrieve workspace knowledge on demand, support multi-turn ownership and revalidation | Independent tasks show repeatable net gains. Faulty versions can be disabled and saved material deleted |

Use independent host configuration for each stage. During trials the task executor can be disabled while the unified preset continues with primitives. After product transition, legacy session presentation remains subject to the current plugin source policy.

## Alternatives considered

**Keep third-party bundles as the primary extension path.** Specialized plugins can save initial development time, but each upgrade brings adaptation, distribution and trust decisions into the user environment. A whole profile is too broad for a short-lived task.

**Concatenate all four presets.** Native and PTC roots compete for one scope and full declarations increase first-request cost. One native root plus a named program entry retains both call styles.

**Use skills, MCP and temporary programs alone.** Prefer this for one-off work. Subscriptions, changing service dependencies and cross-step tool replacement also need a runtime that owns their lifetimes.

**Expose the existing dynamic runner directly.** It demonstrates Cordis composition. Shared mounting, in-process execution and withdrawal before replacement still affect isolation and continuity.

**Permanently install every successful version.** This can reduce regeneration but accumulates obsolete dependencies, environment assumptions and permissions. Users can elect to save knowledge they can revalidate and choose its long-term scope.

<a id="acceptance"></a>
## Acceptance criteria

### Correctness and failure verification

| Scenario | Observation and pass condition |
| --- | --- |
| Unified preset | Create Desktop and Web sessions and inspect the actual first request. Select `pwsh` on Windows and `bash` on corresponding Bash platforms. Manual-only skills stay out of the model catalog |
| Selective loading | Extend [registry tests](../../../../packages/core/tools/tests/registry-composition.spec.ts) and [PTC tests](../../../../packages/core/tool-registry-ptc/tests/ptc.spec.ts) across loading, replacement, old steps, model retries and nested calls. Discovery, name reuse and nested calls cannot grant extra authority |
| Spatial composition | Register the same tool name in two sessions with distinct results. Check that sibling tasks, subagents, forks and unscoped queries cannot read each other’s definitions, results or events. Withdrawing a provider affects only its dependents |
| Temporal composition | Pause an old call at a controlled barrier, race two candidates and separately inject startup failure, cancellation and post-publication crash. At most one commit wins. Check actual outputs, versions and event counts to establish recovery |
| Confinement and revocation | Verify that the real executor blocks unauthorized files, network, subprocesses and host services. Revocation invalidates prior grants. Missing enforcement, denied approval or page loss cannot authorize execution |
| Cleanup and recovery | Compare tool, service, listener, process and temporary file inventories before and after the task. Cover cancellation, dependency cleanup failure, forced exit and restart. Replay executes nothing. Live recovery revalidates |
| History and compatibility | Use keyless recorded sessions to verify model inputs at the first step, replacement, withdrawal, failure and resume. Cover missing, stale and valid checkpoints, old preset selection records, custom presets and restricted SDK callers |
| Third-party retirement | Migrate old configurations with external modules, name collisions, nested patches and executable expressions. Verify blocking before import, exportable originals, repeatable migration and consistent installation rules |

### Measuring actual improvement

Run paired comparisons with the same model version, inference budget, system environment, project snapshot, input, permissions and acceptance script. Separate cold starts from reuse. Randomize order, repeat trials and report sample size, success rate and variation. Fix test responses for external services. Report failures and regressions per task.

| Comparison | Question |
| --- | --- |
| Present presets with a baseline chosen per task in advance | Can one entry cover previous capabilities? |
| Unified preset with primitives and PTC | How much work do discovery and programmatic calls alone save? |
| Unified preset with a fixed first plugin version | Does repeated use repay creation and verification costs? |
| Enable mid-task revision, then enable cross-task reuse separately | What incremental gains come from revision and later reuse? |

Cover a simple file edit, repeated build diagnosis, a long experiment and structured interaction. Record first-step and total tokens for full requests, elapsed time, tool calls, failures, retries, peak resources, human interventions and acceptance. Include discovery, generation, verification, recovery and cleanup in total cost. Time phases of the same run without double-counting parallel work.

Choose the target metric and acceptable variation per task class before evaluation. Expand defaults only when correctness and isolation checks pass, target gains repeat and critical tasks stay within agreed regression limits. For builds check target diagnostic recall, incorrect merges and final build outcome separately. Performance gains remain unmeasured.

## Risks

- **Adaptation moves into model execution.** Maintenance may fall while short tasks incur more initial work. Keep direct tool access and adjust skill triggers using comparative results.
- **The model may optimize visible feedback incorrectly.** Summaries can hide errors and examples may be too easy. The host keeps raw outcomes, independent test data and a way to rerun evaluation.
- **Publication and recovery consume resources.** Coexisting versions occupy extra memory and declaration churn can affect KV Cache. Limit concurrent candidates and update frequency. Measure cache reuse and latency for full requests.
- **Some old features may lack replacements.** Specialized devices, enterprise connectors or custom UI may depend on external implementations. Inventory actual dependencies before transition, map them to built-ins, MCP or task plugins and list remaining gaps.
- **Open decisions.** Prototype the Windows execution backend, first-step budget and task limits. Product decisions cover automatic continuation across turns, sharing scope and the release that retires third-party entry points.
