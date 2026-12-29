---
kind: upgrade-guide
description: Web and Desktop start new sessions with one adaptive tool catalog.
---
# One preset for new Web and Desktop sessions

English | [中文](guide.zh.md)

## Change

Web and Desktop use `adaptive` for new sessions, including reused blank sessions. The preset picker and editor are removed. Saved defaults and explicit requests for other presets no longer select the new session's tools. Existing sessions and their forks retain their recorded presets.

## Migration

Omit `agentPreset` when creating sessions. Keep older preset definitions for recovery. Move any required deployment overrides to `preset-adaptive` after reviewing its plugin list. Use `load_tools` to request additional tools by name. Load `run_program` together with any needed bindings, then use the SDK shown on the next step.
