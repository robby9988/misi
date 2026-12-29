---
kind: package-reference
description: "Expose checkout changes, worktree operations and code review to WinUI."
---

# @deepseek-ai/dsh-forge-panel

English | [中文](README.zh.md)

## Summary

Expose checkout changes, worktree operations and code review to WinUI.

## Table of Contents

- [Use this package](#use-this-package)
- [Understand the implementation](#understand-the-implementation)
- [Further Exploration](#further-exploration)
- [Model Experience](#model-experience)
- [Known Limitations and Deferred Work](#known-limitations-and-deferred-work)
- [Dev Note](#dev-note)

-----

<a id="use-this-package"></a>
## Use this package

Enable the Forge bundle and subscribe to `forgePanel/follow` for the selected Session. Local writes check the displayed revision before modifying files. Review actions use the configured forge provider.

<a id="understand-the-implementation"></a>
## Understand the implementation

[Plugin entry](src/index.ts)

<a id="further-exploration"></a>
## Further Exploration

[WinUI client](../../../apps/desktop-winui/README.md)

<a id="model-experience"></a>
## Model Experience

### Host operations

#### What the model sees

`forgePanel/follow` returns data to the application. Changing worktrees can add a working directory notice through the Session.

#### Token effect

Only the directory notice adds tokens when the working directory changes.

#### KV Cache effect

The notice is appended after the existing prefix.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- Remote review operations require a recognized provider and credentials.

<a id="dev-note"></a>
### Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
