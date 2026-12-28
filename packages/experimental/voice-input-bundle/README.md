---
description: "Enable experimental speech input from the plugin manager."
kind: "package-bundle"
---

# @deepseek-ai/dsh-experimental-voice-input-bundle

English | [中文](README.zh.md)

## Summary

This optional bundle composes a speech Service Definition, the DeepSeek cloud provider, local SenseVoice, Qwen3-ASR and Fun-ASR-Nano providers, authenticated Remote and browser microphone control. Shipped profiles leave it disabled.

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

Open Plugins in the Web sidebar and enable Voice Input, marked by a blue waveform icon. From a terminal, add or remove this bundle in a profile with `misi plugin --profile <name> add @deepseek-ai/dsh-experimental-voice-input-bundle` and `misi plugin --profile <name> remove @deepseek-ai/dsh-experimental-voice-input-bundle`. With a DeepSeek account or API key, cloud recognition is ready and no prompt appears. Without either, a dialog offers Sign in to DeepSeek, Download local model, and Later when the local models need preparation; Download local model opens the bundle details. Complete caches need no setup prompt. In the details, choose Download and prepare; the collapsed current-step summary expands to the complete step list. Downloads report actual bytes; verification and loading show elapsed time. Once ready, click the microphone between the model selector and Send, then Stop to insert a transcript. Bundle details store the recognizer and language through the Settings service. Disabling the bundle cancels active work; cached assets remain on disk.

Recognition defaults to Automatic: a signed-in DeepSeek account or a configured DeepSeek API key uses the DeepSeek cloud provider, otherwise the first local provider ready in the bundle's `autoOrder` (SenseVoice, Qwen3-ASR, then Fun-ASR-Nano) is used. The cloud provider sends recordings to the DeepSeek service as its [README](../speech-to-text-deepseek/README.md) describes.

-----

<a id="understand-the-implementation"></a>
## Understand the implementation

<details>
<summary>Maintainer details — click to expand</summary>

The static `cordis.patch.yml` adds seven voice rows: the `speech-to-text` service with `defaultProvider: auto` and `autoOrder: [deepseek-asr, sensevoice-local, qwen3-asr-local, funasr-nano-local]`; the `speech-to-text-sensevoice`, `speech-to-text-qwen3-asr` (`providerId: qwen3-asr-local`, `modelFamily: qwen3-asr`) and `speech-to-text-funasr-nano` (`providerId: funasr-nano-local`, `modelFamily: funasr-nano`) rows, which share the cache directory from `dshHomePath`; and the `speech-to-text-deepseek`, `api-speech-to-text` and `ui-voice-input` rows. Optional-bundle installation makes the package available to management without selecting it in default profiles. The browser contribution owns its generated Remote mount; stable API Remotes do not import experimental code.

</details>

-----

<a id="further-exploration"></a>
## Further Exploration

[Voice input subsystem](../../../docs/subsystems/voice-input.md)

-----

<a id="model-experience"></a>
## Model Experience

None, as recordings and preparation remain outside model requests; ordinary user submission owns any later text.

#### KV Cache effect

No direct effect; ordinary submission owns the message content.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- The bundle supplies one cloud provider and three local model families (SenseVoice, Qwen3-ASR and Fun-ASR-Nano). Additional providers register with the same service under distinct ids. The bundle does not add a model tool or change the agent loop.
- Installing Misi also installs `sherpa-onnx-node` and its platform-specific native runtime, including ONNX Runtime, even when this bundle is disabled. Runtime installation adds disk and download costs separate from the models downloaded by Download and prepare; the native package size varies by platform and version.

-----

<a id="dev-note"></a>
### Dev Note

<details>
<summary>Maintainer details — click to expand</summary>

None.

</details>
