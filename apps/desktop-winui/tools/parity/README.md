# WinUI Remote catalog

English | [中文](README.zh.md)

Build workspace artifacts first. Run `node apps/desktop-winui/tools/parity/generate.mjs` from the repository root after changing a Typert descriptor. The generator reads built package descriptors, including optional packages. The active Desktop profile and caller permissions determine runtime availability.

Core clients use generated fields such as `RemoteEndpoint.Session.List`. Removing a field breaks compilation. HTTP and WebSocket clients check the declared mode before sending a request. App pages call Core operations.

Run `node apps/desktop-winui/tools/parity/generate.mjs --check` to detect stale C# and `node apps/desktop-winui/tools/parity/check.mjs` for the JSON report. The scan rejects App RPC calls and catalog literals, unknown Core targets, unresolved calls, mode mismatches and an empty set of matches.

The scan counts Core calls at the field selection, including typed read and write helpers and binary downloads. It excludes tests, generated Core files and the internal Gateway event channel. Text matches can include unreachable code and comments.
