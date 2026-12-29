# WinUI Windows signing

English | [中文](README.zh.md)

Use a trusted Windows x64 checkout with PowerShell 7 and the SafeNet hardware token. Restrict access to the local `apps/desktop-winui/.env.windows` file and the runner account. Any process running under that account can read the file or invoke the device. SafeNet may reuse authentication and SignTool receives the PIN on its command line.

Set `DSH_DESKTOP_WINDOWS_CER_FILE` to the public leaf certificate and `DSH_DESKTOP_WINDOWS_SIGNTOOL` to SignTool. Relative paths resolve beside the file. Supply the matching `DSH_DESKTOP_WINDOWS_KEY_CONTAINER` and `DSH_DESKTOP_WINDOWS_TOKEN_PIN`. The PIN must exclude closing brackets, double quotes and line breaks. Keep all four fields out of logs and Git.

Follow the [installer instructions](../packaging/README.md) with `-Sign`. Preflight checks token identity before signing. Each hardware attempt holds a per-user interlock. Timestamping and trust checks run separately. On failure stop and inspect the output signing records, token status and remaining PIN attempts with the operator. Only after administrator approval and confirmation that the previous signer has stopped may the operator archive and remove the retained `~/.dsh-desktop-signing/attempt.json` and retry in a fresh output directory.
