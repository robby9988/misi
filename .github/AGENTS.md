# GitHub Actions

Keep [CI](workflows/ci.yml) available to pull requests, pushes to master and manual runs. Use GitHub-hosted runners and keyless checks. Build Host artifacts before running checks that load them. Run native WinUI x64 commands under PowerShell on Windows Server 2025.

The manual [WinUI installer build](workflows/winui-package.yml) uploads an unsigned installer and its SHA-256 records. Follow the [hardware signing procedure](../apps/desktop-winui/windows-signing/README.md) on a trusted Windows workstation for signed releases.
