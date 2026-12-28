# Discover MCP tools in Windows PowerShell

English | [中文](mcp-pwsh.zh.md)

The Windows PowerShell MCP adapter (`@deepseek-ai/dsh-mcp-pwsh`) is enabled by default in the shipped Windows Web and Desktop profile so an agent using persistent `pwsh` can browse MCP tools through `mcp:` and read only the schemas needed for its task; it does not install or authorize any server for you.

## Add persistent PowerShell (optional overlay)

On Windows, pass the [persistent PowerShell overlay](../../../apps/cli/config/examples/mcp-pwsh.cordis.yml) when starting the Web profile to pair the already-mounted `mcp-pwsh` adapter with a persistent `pwsh` terminal:

```powershell
misi web --patch "$PWD/apps/cli/config/examples/mcp-pwsh.cordis.yml"
```

Start a new session. This example replaces the complete `adaptive` declaration and selects a persistent PowerShell tool with `eventDrivenReadiness: true`. Merge any custom rows into the full `config.plugins` list before starting. Use one overlay at a time because each mounts its own terminal service.

The overlay selects a PowerShell terminal backend and the persistent tool over the Web profile's default `mcp-pwsh` filesystem discovery, preserving the configured file sandbox and approval policy. Managed servers in the Web profile inherit `defaultConnectionMode: on-demand`, `defaultToolLoading: search`, and `defaultToolMetadataCacheTtlMs: 300000` from `mcp-manager` to avoid injecting all schemas up front; servers explicitly set to `eager` retain their original tool-definition cost.

The selected shell must permit `FullLanguage`, `Add-Type`, and the local pipe. ConstrainedLanguage, missing components, or failed initialization produces an explicit fallback message; use the server's existing `search_tools` and `load_tools` tools in that environment. Windows PowerShell 5.1 and native restricted-token pipe behavior need validation on the target Windows machine before enabling this adapter for unattended work.

## Discover a tool

Ask the agent to run these commands through its persistent `pwsh` tool, replacing `demo` with a configured server name:

```powershell
Get-ChildItem mcp:\tools
$page = Find-McpTool -Server demo -Query 'lookup'
$page.Tools | Select-Object Name, Description, Path
```

Each result is bounded. If the page has a `NextCursor`, pass it with the same query:

```powershell
Find-McpTool -Server demo -Query 'lookup' -Cursor $page.NextCursor
Get-McpToolSchema -Server demo -Name employee_lookup
```

Directory paths use encoded identifiers; use the `Path` returned by discovery with `Get-Content`. Original names remain available as object properties. The drive supports PowerShell navigation and reading, not `rg`, Win32 file paths, recursive export, or file modification.

## Load, then invoke

The agent calls the server's existing `mcp__demo__load_tools` with the selected raw names. Loading affects the next model step. In that later step it can use:

```powershell
Invoke-McpTool -Server demo -Name employee_lookup -ArgumentsJson '{"email":"ada@example.test"}' -AsJson
```

The Host checks the exact tool definition and asks for approval. Approval is tied to that nested call; the shell cannot provide its own Agent identity, approval, or credentials. Calls that are unloaded, out of scope, or absent from the current model step fail before the remote operation. A read-only annotation on an MCP tool does not bypass approval. Administrators may configure `trustedReadOnlyTools: { demo: [employee_lookup] }` on the bridge after reviewing the actual server and operation. That exact allowlist skips only the bridge's extra one-shot prompt; ordinary tool policy, scope, model-step admission and audit remain active. Unlisted tools and all resource reads retain explicit approval.

## Read resources explicitly

Resource operations execute through the existing resource tools, with this adapter's additional per-call approval and current model-step admission checks:

```powershell
Get-ChildItem mcp:\resources
Find-McpResource -Server demo
Find-McpResource -Server demo -Templates
Get-McpResource -Server demo -Uri 'docs://guide/start' -AsJson
```

Use the returned resource URI verbatim. Resource pages retain the server's continuation cursor, and binary contents remain base64 in the result. Discovery does not create local copies or attach credentials to paths.

## Disable or recover

Set the adapter's `discoveryMode` to `legacy` or remove its overlay to return to the existing MCP discovery configuration. Unloading the adapter closes its relay and resets its PowerShell session. If it is added to an already used persistent shell, that shell restarts before initialization and the agent retries its command.

MCP authority ends when each `pwsh` call returns. An idle shell or background process cannot continue invoking tools. A timeout or lost response can leave a remote write's outcome unknown; check the Session's nested tool result and the external system before retrying. The [package reference](../../../packages/mcp/mcp-pwsh/README.md) lists budgets and compatibility limits.
