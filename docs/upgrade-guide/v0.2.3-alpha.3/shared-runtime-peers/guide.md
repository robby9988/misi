---
kind: upgrade-guide
description: "Hosts installing individual harness packages must supply shared scope, error and shell peers for the packages they use."
---

# Shared peers for standalone package installations

English | [中文](guide.zh.md)

## Change

Hosts that manage peers manually must supply `@deepseek-ai/dsh-scope` for `@deepseek-ai/dsh-llm`. Model adapters use the same scope identity table as tool registrations. Packages that previously obtained `HarnessError` through the model package now declare `@deepseek-ai/dsh-error` directly. The terminal backend `@deepseek-ai/dsh-terminal-bash` now takes PowerShell helpers from the `@deepseek-ai/dsh-shell` peer. Hosts relying on the tools package to bring in the concrete agent loop must install the loop explicitly.

## Migration

1. Check the upgraded packages’ `peerDependencies`. In the host’s `package.json`, add the listed peers to `dependencies` at versions matching the harness release. Include `@deepseek-ai/dsh-agent-loop` if the host loads that implementation.
2. Run `pnpm install` in the host project and inspect `pnpm peers check` for unresolved peers.
3. Run `pnpm why @deepseek-ai/dsh-scope` and `pnpm why @deepseek-ai/dsh-error`. Verify the host and its plugins resolve one shared instance of each package they use.
