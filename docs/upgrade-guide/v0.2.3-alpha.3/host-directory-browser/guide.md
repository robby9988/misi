---
kind: upgrade-guide
description: Desktop Host uses directory browsing and returns an unavailable error for native directory picking.
---

# Browse directories on Desktop Host

English | [中文](guide.zh.md)

## Change

The desktop profile now serves `directoryPicker/list` and `directoryPicker/createDirectory` through the browse backend. Calls to `directoryPicker/pick` return `directory-picker/unavailable`.

## Migration

1. Use WinUI FolderPicker for local selection. For Host paths, grant global access to the browse methods and call `directoryPicker/list` with an absolute path.
2. Supply an absolute parent path and a single child name to `directoryPicker/createDirectory`.
3. List the parent again and verify the new entry appears.
