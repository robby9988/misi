# WinUI Remote 目录

[English](README.md) | 中文

请先构建工作区产物。修改 Typert 描述符后，在仓库根目录运行 `node apps/desktop-winui/tools/parity/generate.mjs`。生成器会读取已构建的包描述符（包括可选包）；运行时可用性由当前启用的 Desktop 配置与调用方权限决定。

运行 `node apps/desktop-winui/tools/parity/generate.mjs --check` 可检测陈旧的生成 C# 代码，运行 `node apps/desktop-winui/tools/parity/check.mjs` 可输出 JSON 对比结果。出现未知字面量端点、单次/流式调用不匹配或匹配端点集合为空时，对比将失败。

扫描器识别 App 与 Core 中使用字面量或同文件字符串常量的直接 RPC 调用，排除生成文件、测试项目与传输层内部事件通道。`unresolved` 中的动态参数需单独审查。文本匹配可能涵盖不可达代码与注释，请独立核实 UI 可达性、权限与运行时结果。
