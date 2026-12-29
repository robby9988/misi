---
kind: upgrade-guide
description: 桌面 Host 改用目录浏览，调用原生选择器时返回不可用错误。
---

# 在桌面 Host 浏览目录

[English](guide.md) | 中文

## 变更

桌面配置通过浏览后端提供 `directoryPicker/list` 和 `directoryPicker/createDirectory`。调用 `directoryPicker/pick` 时返回 `directory-picker/unavailable`。

## 迁移

1. 本机选择目录请使用 WinUI FolderPicker。浏览 Host 路径时，为浏览方法授予全局访问权限，使用绝对路径调用 `directoryPicker/list`。
2. 向 `directoryPicker/createDirectory` 提供绝对父路径和单个子目录名。
3. 重新列出父目录，确认新目录已出现。
