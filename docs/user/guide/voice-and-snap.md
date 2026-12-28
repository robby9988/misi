# Voice input and Desktop Snap

English | [中文](voice-and-snap.zh.md)

Voice input and Desktop Snap are both optional desktop workflows: voice recognition ships as the experimental **Voice Input** bundle that you switch on in **Plugins**, and Snap is the Desktop screen-capture overlay that inserts an annotated screenshot into a conversation. The **Desktop global shortcuts** row in Settings controls both global accelerators and the Windows push-to-talk key.

## Turn on voice input

Open **Plugins** in the Web or Desktop sidebar and switch on **Voice Input**, marked by a blue waveform icon. Recognition defaults to **automatic**: with a signed-in DeepSeek account or a configured DeepSeek API key, cloud recognition (`deepseek-asr`) is ready and no prompt appears. Without either, a dialog offers **Sign in to DeepSeek**, **Download local model**, and **Later** when the local SenseVoice model needs preparation; **Download and prepare** in the bundle details installs it and reports actual bytes. Complete caches need no setup prompt.

Once recognition is ready, click the microphone between the model selector and Send, allow microphone access, and click **Stop** to insert the transcript into the conversation draft. **Cancel** or Escape discards the capture. The bundle details store the recognizer and language through the Settings service. Disabling the bundle cancels active work; cached assets stay on disk. Browser microphone access requires HTTPS or loopback and the operating system's permission.

## Desktop voice capsule

In Misi Desktop, the voice toggle shortcut (default `Alt+Space`) works while the application is in the background: it opens a floating voice capsule that shows the live audio level, with **Stop**, **Send**, and **Cancel** actions. When no Voice Input consumer is active, the toggle opens the **Plugins** list instead of recording.

## Desktop global shortcuts and Windows push-to-talk

Open **Settings → General → Interaction and shortcuts → Desktop global shortcuts**. The row appears only in the Desktop app. It edits:

- **Voice toggle shortcut** — the Desktop-wide accelerator that toggles voice capture (default `Alt+Space`).
- **Snap shortcut** — the Desktop-wide accelerator that opens the Snap overlay (default `Alt+Shift+A`).
- **Physical push-to-talk** (Windows) — hold the right-side key (right Alt by default, or right Ctrl) to record. It takes effect only while the Voice Input plugin is enabled and its consumer is active; the hook is loaded lazily and stopped again when the plugin is disposed or the app suspends.

Leave an accelerator field empty to disable it. Each shortcut shows a status badge: **Registered**, **Conflict** (another program owns the combination), **Disabled** (empty), or **Unsupported** (the system refuses the accelerator). The push-to-talk row shows **Active**, **Inactive** (a consumer is missing), **Disabled**, or **Unavailable** (non-Windows hosts). Preferences persist in Desktop's `userData/multimodal.json`, and every write refreshes from the main process.

## Desktop Snap

Press the Snap shortcut (default `Alt+Shift+A`), or choose **Snap Screen** from the Windows tray menu, to capture the display under the cursor into a frozen overlay:

- Drag to select a region, press `F` for the full screen, or press Esc to cancel.
- Annotate the selection with **Pen**, **Rect**, and **Arrow**, or use **Undo** and **Reset**.
- Add a note in the note bar. With the Voice Input plugin active, dictation appears in the preview and **Tab** adopts it into the note.
- **Add to draft** inserts the PNG (named `snap-YYYYMMDD-HHmmss.png`) and the note into the active conversation draft; **Send** uploads the image and submits the conversation once the upload finishes. With no active Session, a fallback notice appears.

The Windows tray menu also has a **Voice Input** entry that toggles the same voice capture as the shortcut.

## Further Exploration

- [Voice input subsystem reference](../../subsystems/voice-input.md) — provider selection, failure codes, and the experimental packages.
- [Voice input bundle README](../../../packages/experimental/voice-input-bundle/README.md) — provider order, preparation, and settings.
- [Voice input client README](../../../packages/experimental/client-ui-voice-input/README.md) — microphone control, preparation prompts, and the Desktop bridge.
