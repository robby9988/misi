# WinUI Remote catalog

English | [中文](README.zh.md)

Build workspace artifacts first. Run `node apps/desktop-winui/tools/parity/generate.mjs` from the repository root after changing a Typert descriptor. The generator reads built package descriptors, including optional packages. The active Desktop profile and caller permissions determine runtime availability.

Run `node apps/desktop-winui/tools/parity/generate.mjs --check` to detect stale generated C# and `node apps/desktop-winui/tools/parity/check.mjs` to print the JSON comparison. The comparison fails on unknown literal endpoints, mismatched unary or streaming calls, or an empty set of matched endpoints.

The scan recognizes direct RPC calls using literals or same-file string constants in App and Core. It excludes generated files, test projects and the transport's internal event channel. Review dynamic arguments in `unresolved` separately. Text matches can include unreachable code and comments. Confirm UI reachability, permissions and runtime results independently.
