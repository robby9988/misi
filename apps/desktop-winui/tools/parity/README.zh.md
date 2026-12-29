# WinUI Remote 目录

[English](README.md) | 中文

请先构建工作区产物。修改 Typert 描述符后，在仓库根目录运行 `node apps/desktop-winui/tools/parity/generate.mjs`。生成器会读取已构建的包描述符（包括可选包）；运行时可用性由当前启用的 Desktop 配置与调用方权限决定。

Core 客户端使用 `RemoteEndpoint.Session.List` 等生成字段。删除引用中的字段会导致编译失败。HTTP 与 WebSocket 客户端在发送请求前检查声明的模式。App 页面调用 Core 提供的业务方法。

运行 `node apps/desktop-winui/tools/parity/generate.mjs --check` 可检测过期的 C#，运行 `node apps/desktop-winui/tools/parity/check.mjs` 可输出 JSON 报告。遇到 App 直接调用 RPC 或使用目录端点字面量、Core 端点未知、调用无法解析、模式不匹配或匹配集合为空时，检查失败。

扫描器在选择端点字段的位置统计 Core 调用，包括强类型读写辅助方法与二进制下载。扫描排除测试、Core 生成文件与 Gateway 内部事件通道。文本匹配可能涵盖不可达代码与注释。
