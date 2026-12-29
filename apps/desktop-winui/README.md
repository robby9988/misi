# Misi native desktop client

English | [中文](README.zh.md)

After building the workspace Desktop Host on Windows x64, run `dotnet build apps/desktop-winui/Misi.Native.sln -c Release -p:Platform=x64`. When launching from the repository, pass `--repo-root` and the absolute repository path to `Misi.Native.App.exe`. Installed builds load the bundled Host from the installation directory. The launcher uses the Host memory profile to set the Node heap limit unless a caller supplies `--max-old-space-size`. Startup fails if the required limit cannot be resolved. You can draft a prompt during startup. Send becomes available after the Host handshake and initial workspace load.

To attach to an existing local Desktop Host, pass `--attach-url` with an `http` or `https` loopback URL, such as `http://127.0.0.1:3080`, `http://localhost:3080`, or `http://[::1]:3080`. Non-loopback addresses and URLs containing user information, queries, or fragments are rejected. Pass the desktop secret as one line on redirected standard input with `--attach-secret-stdin`, or through the `MISI_ATTACH_SECRET` environment variable. Standard input is read only when explicitly requested and redirected, with a 10-second timeout. Explicit standard input takes precedence over the environment variable, which takes precedence over the deprecated `--attach-secret` argument. The legacy argument remains supported for existing callers but emits a deprecation warning without printing the secret.

The sidebar's "Pinned folders" and "Recent tasks" sections collapse independently, and the arrow next to Misi collapses the entire sidebar. The usage and cost view displays a daily dot matrix of recent usage; click a day to select the queried date.

The home view lets you re-add the six most recently selected files from the current run, inspect pending confirmation counts, and check scheduled task status. Choosing "Organize folder" or "Summarize document tables" creates an editable draft; after sending, the model decides whether to generate interactive cards. When the agent asks questions, select options or enter a custom answer and submit the batch. Reopening the task restores pending questions. Replies after the wait expires arrive as new messages.

Interactive cards evaluate expressions and nested properties to a maximum depth of 12. Interactive lists can offer controls to add and remove rows. The card keeps edits locally until you submit them. If a required field is empty, the card displays a message and disables submission until you fill it in or remove the row. A closed card stays read-only.

Interactive tables let you pick a numeric column and plot a bar or line chart from the filtered and sorted rows. Totals, averages, and extrema aggregate all matching rows, while charts render up to 20 values. While awaiting action, tables bound to `rowsPath` support inline editing of text, numbers, and booleans; edits stay in a draft and submit against the original rows when the card is sent. Confirmations with a checklist display each option and its checked state. Diff cards locate the original text in the document and preview revisions, requiring selection first when paragraphs repeat, and save accepted changes to a separate copy.

"Workspaces and files" browses, searches, and watches the active task's workspace directory with name or size sorting. Click a folder to expand its subtree, or open a directory from the menu. Click "Refresh" after directory changes to reload the listing. At 680 DIP or wider, the browser displays the directory tree and preview side by side. Text previews show up to 200 lines per page and must be reopened if the file version changes while paging. Image and DOCX, XLSX, and PPTX previews are capped at 32 MiB; Office previews extract body text, cached cell values, or slide text. "Add to task" in the file menu attaches the local path to that task's draft, where it can be removed before sending.

Open or pin "Task goals" and "Skill market" from "More". Narrow windows switch among the same group from the top dropdown menu.

"Task goals" manages the active task's objective, turn limit, and pause, resume, complete, and clear actions. The progress bar shows started turns as a share of the budget. For resumable subagents, you can queue instructions, guide the next step, or switch models. Active cards refresh every three seconds and show turn, queue, guidance, and model state. Confirm an interrupt to stop a running subagent.

"Skill market" searches skills by source and previews files, diffs, and review findings before installation. When choosing workspace scope, enter a registered path. You can update invocation permissions and roll back installed files to a saved snapshot. Check the matching file digest after rollback. The lock version may still refer to the newer installation.

"Scheduled tasks" configures execution time, task prompt, and delivery target. Selecting "Weekday evenings" preselects Monday through Friday at 17:30, and individual days can be toggled. Verify the time zone and delivery target before saving.

"Model providers" under "Models and permissions" queries the model catalog, searches models, and compares base pricing between two routes using the Host pricing catalog. Click an extension name to inspect its manifest and notes, and filter by enabled state or manageability under "Single plugin" in "Plugins and MCP".

The "More" menu provides Models and permissions, Plugins and MCP, Computer assist, Usage and memory, and Terminal and sharing. Open a task first before using task-scoped actions. Advanced settings under Models and permissions edit individual JSON fields per configuration group using the current revision to prevent overwriting concurrent edits. Secrets are managed separately by the credential service.

Computer assist shows task permissions, tool history screenshots, background jobs, and available commands. "Window preview" displays the chosen local window beside the five most recent tool actions for the current task, letting you answer approval requests, request a stop, or switch back to the original window. "Pause preview" hides only the local preview while the background task continues running. "Web browsing" loads WebView2 on the first page open and stores browsing data in the active profile directory.

Workspace memory and context compaction call the Host command service, saving command inputs and results in the task. Click "List all memories" to search summaries, edit body text, pin, or archive entries; reload an entry on update conflict.

The shell selection takes effect when a task terminal is first created. The SSH target list is stored in the active profile directory, and connections open in an independent Windows OpenSSH terminal. The Sharing and Connectors pages expose entry points to enable optional modules; set a relay URL before creating a share. The optional sharing service lets owners check their identity and publishing permission, review access history, and restrict visitors to selected plugin actions.

Open Task history under More to browse messages, mark tasks read or unread, submit feedback and see related task usage. Files and voice supports file and task references, Office previews, transcription, read-aloud and chat archive import. Review uploads before sending files. Enable optional extensions when prompted.

Use Code and reviews to manage worktrees, change requests and reviews. Remote actions require provider access. Under Plugins and MCP, Extension runtime lets you approve a version, load it, stop it or remove it. WinUI interprets a restricted subset of client code for text, containers, buttons and local state. Each call from a control to its Host method needs confirmation. Closing or refreshing the page unloads the controls. The client reports activation, guard failures and rendering failures to the Host. Extensions requiring a browser DOM or arbitrary JavaScript need a compatible client implementation.

Opening a change request keeps its Host subscription active until the review closes, so file differences and discussions remain available even when no task tracks the change. After saving a reading voice, you can preview it with the same selection.

The sign-in page reads the current account before subscribing to changes. Editing a scheduled task loads its latest saved details. Advanced settings can reset one group with user overrides and no secret fields. After confirmation the client submits the saved revision, clears the overrides and reloads the group.

Interactive Office preview uses the local Desktop Host and D3D11 shared textures. WinUI copies each accepted texture to a CPU bitmap before returning the frame credit. The slideshow can pause, resume, resize and reconnect. Without the native receiver or a compatible adapter, the preview uses individual pages. Set `MISI_WINUI_OFFICE_TRANSPORT=pagePreview` before launch to select that mode explicitly.

"Task controls" under "Task goals" manages queued messages and presets for blank tasks. Answer live questions from the notification bar or answer continued questions in task controls. "Account and notifications" reads profile, balance and notifications, and checks active tasks before sign-out. "Plugin market and authorization" manages indexes, compatibility exemptions and connector accounts when available. The skill market supports source changes, local document import, review and removal.

WinUI refreshes `dynamicCordisRunner/inventory` when the extensions page loads and after enabling, disabling, installing or removing a plugin. It also refreshes after dynamic version changes.

Run `dotnet test apps/desktop-winui/src/Misi.Native.Tests -c Release` to verify the native client. Set `MISI_TEST_NATIVE_PTY=1` to enable real terminal tests, and set `MISI_TEST_SETTINGS=1` and `MISI_TEST_EXTENSIONS=1` to enable isolated Host settings and extension tests. See the [interface tool guide](tools/parity/README.md) for catalog generation and scan coverage.

Set `MISI_TEST_NATIVE_D3D=1` for hardware texture and pipe tests. Set `MISI_TEST_MARKET=1` and `MISI_TEST_SESSION_CONTROLS=1` for the isolated market and Session tests.
