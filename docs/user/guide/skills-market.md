# Skill market and governance

English | [中文](skills-market.zh.md)

The **Plugins** page in the shipped Web and Desktop profile includes a **Skills** tab beside the Installed view. Open **Plugins** in the left sidebar, then choose **Skills**, to browse configured skill sources read-only, inspect their code before install, and govern installed skills in one place.

## Discover skills

**Discover skills** searches the selected configured source without writing to disk or running scripts. A source failure stays isolated to that source and offers a retry while the other sources remain usable. **Manage skill sources…** adds or removes `skills-sh`, `github`, `well-known`, and `dsh-index` entries; the shipped default source is `skills.sh`.

Browsing and searching stay read-only. The local static security audit and tree hashing run before any install, and no file is written before the audit finishes.

## Inspect before install

Selecting a discovered skill fetches bounded files in memory and renders four inspection tabs:

- **Overview** — the `SKILL.md` Markdown, origin metadata, scope, and model-invocable controls. A layered Skill Pack shows a badge with its guide count.
- **Files & source** — bounded text previews with badges for companion scripts and blocked binaries.
- **Security audit** — the determininistic local audit digest and findings with line numbers and file jump, an amber risk confirmation when scripts or warnings are present, and a hard block when disallowed binaries or unsafe paths appear.
- **Versions & diff** — the pre-update file diffs against an installed copy in the selected scope.

A blocked skill never reaches disk. A risky skill installs only after you acknowledge its audit report, which the installer re-checks before writing.

## Installed view and governance

The **Installed ({count})** view loads the skill manager inventory and governance report together. It shows the catalog token budget meter (the estimated tokens of model-invocable skills against the configured budget), collapsible stale, overlap, and shadow governance recommendations with one-click **Switch to manual /skill** and **Disable** actions, and per-skill invocation counts.

Each skill row offers inline **Enabled** and **Model auto-invoke** toggles for managed and external skills, a file preview, live `skills-lock.json` version 2 integrity verification, retained snapshots with rollback, and uninstall confirmation. External and bundled skills are read-only on disk, so rollback and uninstall apply only to managed skills.

## Model-side market search tool

The read-only `skill_market` tool is enabled by default in the `adaptive`, `standard`, `ptc`, and `cordis` presets (and in `dsh-base` for non-Web profiles), while the `minimal` preset omits it; the bundled `pathfinder` Skill Pack also enables `modelInvocable: true` by default. When available, the model searches one configured source within bounded HTTP and archive limits, previews an entry together with the same deterministic audit report and diff, and delegates a confirmed install to the skill manager. A blocked tree never reaches disk, and a risky tree requires the audit digest the user acknowledged.

The Skill tab and the plugin indexes in the **Discover** tab use the same Plugins page; see [Plugin indexes](./plugin-market.md) for bundle discovery and the read-only `plugin_market` tool.

## Further Exploration

- [Skills subsystem reference](../../subsystems/skills.md) — skill registry, providers, frontmatter, and Skill Pack layout.
- [Skill market client README](../../../packages/client/ui-skill-market/README.md) — the Skills tab, inspection tabs, and store.
- [Skill audit README](../../../packages/skill/skill-audit/README.md) — static checks, tree hashing, and the `skills-lock.json` codec.
