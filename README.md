<p align="center">
  <img src="assets/brand/misi-lockup-vertical.svg" alt="Misi (迷思)" width="180" />
</p>

# Misi (迷思)

English | [中文](README.zh.md)

Misi (`misi`, 迷思) is an independent Windows-first, plugin-native agent workbench created by Ye Zhe (叶喆), built on the kernel of the open-source [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness) project under the MIT License (see [LICENSE](LICENSE) and [NOTICE](NOTICE)).

It is built on an **everything-is-a-plugin** architecture powered by [Cordis](https://github.com/cordiverse/cordis), whose design is described in [_A Programming Paradigm for Spatiotemporal Composability_](https://arxiv.org/abs/2608.25512), and features a Windows 11 dual-theme workbench, native multimodal voice and screen-snap workflows, declarative A2UI surfaces, and first-class Windows desktop/PowerShell tooling.

## Developer preview

Misi is in _developer preview_ and iterating rapidly. **THERE WILL BE COMPATIBILITY-BREAKING CHANGES.**

Review the [safety notice](SAFETY.md) before running the project.

## Run

### Run from source

To run from a repository checkout:

```sh
git clone https://github.com/robby9988/misi.git
cd misi
pnpm install
pnpm run build
dotnet build apps/desktop-winui/Misi.Native.sln -c Release -p:Platform=x64
```

The desktop client is the native WinUI 3 application, which runs on Windows x64 and needs the .NET 8 SDK plus Node.js on `PATH`. `pnpm run build` prepares the repository artifacts, including the Desktop Host entry `apps/desktop-host/lib/index.js` that the client launches through `apps/desktop-winui/host-bridge/launcher.mjs`. After the `dotnet build`, start the `Misi.Native.App.exe` it produced and pass `--repo-root` followed by the absolute repository path, so the client uses the repository's Desktop Host. User data lives under `~/.misi` (overridable via `MISI_HOME`). See the [native desktop client README](apps/desktop-winui/README.md) and the [installer guide](apps/desktop-winui/packaging/README.md).

## Brand assets

Reusable standalone vector assets live under [`assets/brand/`](assets/brand/misi-mark.svg): the full Brain-Leaf-Maze mark (`misi-mark.svg`, `misi-mark-light.svg`, `misi-mark-dark.svg`), compact 16px–28px LOD mark (`misi-mark-compact.svg`), geometric wordmark (`misi-wordmark.svg`), and vertical/horizontal lockups (`misi-lockup-vertical.svg`, `misi-lockup-horizontal.svg`).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md).

## Development

Start with the [development guide](docs/development.md) and [architecture documentation](docs/architecture.md).

`make help` lists the short Make targets for the repository build and clean commands; the development guide documents the underlying package scripts.

For agents, follow [AGENTS.md](AGENTS.md).

## Acknowledgements

Misi is an independent project. It builds on the DeepSeek Harness kernel and draws on the open-source projects and community work listed below. Each project remains under its own license.

### Kernel and framework

- [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness) (MIT) — the kernel Misi is built on. See [NOTICE](NOTICE).
- [Cordis](https://github.com/cordiverse/cordis) (MIT) — the plugin framework behind the everything-is-a-plugin architecture.

### Open-source projects and community inspirations

- [fast-anything](https://github.com/EL4CTEO/fast-anything) (Apache-2.0) — used to accelerate the native patch engine and measure the performance gain.
- [vercel-labs/skills](https://github.com/vercel-labs/skills) v1.12.2 (MIT) — the skill tree digest algorithm followed by the skill audit.
- [skills.sh](https://skills.sh/) — the default skill marketplace source of the skill market.
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) (Apache-2.0) — the local speech recognition runtime.
- [Qwen3-ASR](https://github.com/QwenLM/Qwen3-ASR) and [Fun-ASR](https://github.com/FunAudioLLM/Fun-ASR) (Apache-2.0) — the Qwen3-ASR-0.6B and Fun-ASR-Nano models used for local speech recognition.
- [A2UI](https://github.com/a2ui-project/a2ui) (Apache-2.0) — the A2UI v1.0 protocol and component specification behind the declarative A2UI surfaces.
- [Pathfinder](https://github.com/liliMozi/pathfinder) (MIT) — design inspiration for the bundled `skill-pack-pathfinder` layered reasoning pack.
- [@poteto (Lauren Tan)](https://x.com/poteto) and [pstack](https://github.com/cursor/plugins/tree/main/pstack) (MIT) — agent prompt engineering and workflow principles.

### Upstream third-party components

DeepSeek Harness itself adapts or includes the following work, which Misi inherits with the kernel:

- [OpenAI Codex](https://github.com/openai/codex) `apply-patch` (Apache-2.0) — patch parsing and text updates in `packages/fs/fs-patch` (see its [LICENSE](packages/fs/fs-patch/LICENSE)).
- [kermanx/dsh-progress-check](https://github.com/kermanx/dsh-progress-check) (MIT) — scheduler and report mechanism in the experimental timeline (see its [third-party notices](packages/experimental/timeline/docs/THIRD_PARTY_NOTICES.md)).

Third-party dependencies and their licenses are disclosed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## License & Attribution

[MIT](LICENSE) — see [NOTICE](NOTICE) for upstream DeepSeek Harness attribution.
