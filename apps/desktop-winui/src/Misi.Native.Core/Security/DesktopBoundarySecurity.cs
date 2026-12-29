using System.IO;
using System.Text.RegularExpressions;

namespace Misi.Native.Core.Security;

public readonly record struct BoundaryValidationResult<T>(bool IsValid, T? Value, string? Error)
{
    public static BoundaryValidationResult<T> Ok(T value) => new(true, value, null);
    public static BoundaryValidationResult<T> Fail(string error) => new(false, default, error);
}

/// <summary>
/// Centralized security boundary validators for WinUI 3 desktop surfaces:
/// WebView2 navigation & permissions, external URI opening, local folder opening,
/// SSH target arguments, and remote MCP / plugin / skill-market service URLs.
/// </summary>
public static partial class DesktopBoundarySecurity
{
    public const int MaxUriLength = 4096;
    public const int MaxServiceUriLength = 2048;
    public const int MaxLocalPathLength = 1024;
    public const int MaxSshHostLength = 253;
    public const int MaxSshUserLength = 64;
    public const int MaxServiceNameLength = 128;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Normalizes a user-entered address bar string for the embedded WebView2 browser and validates it.
    /// Does not prepend <c>https://</c> when an explicit non-http(s) URI scheme is already present
    /// (for example <c>javascript:</c>, <c>file:</c>, <c>data:</c>, <c>ms-settings:</c>).
    /// </summary>
    public static BoundaryValidationResult<Uri> NormalizeWebViewAddressInput(
        string? raw,
        Uri? blockedHostOrigin = null)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return BoundaryValidationResult<Uri>.Fail("Address is empty.");
        }

        var trimmed = raw.Trim();
        if (ContainsDisallowedUriCharacters(trimmed))
        {
            return BoundaryValidationResult<Uri>.Fail("Address contains disallowed control characters or backslashes.");
        }

        if (!trimmed.Contains("://", StringComparison.Ordinal)
            && !HasExplicitSchemePrefix(trimmed))
        {
            trimmed = "https://" + trimmed;
        }

        return ValidateWebViewNavigationUri(trimmed, allowAboutBlank: false, blockedHostOrigin: blockedHostOrigin);
    }

    /// <summary>
    /// Validates a navigation target inside the untrusted embedded WebView2 browser.
    /// Permits only <c>http</c>/<c>https</c> (and optionally <c>about:blank</c>), rejects embedded
    /// credentials (<c>UserInfo</c>), control characters, backslashes, and loopback requests aimed
    /// at the private local Misi Host origin.
    /// </summary>
    public static BoundaryValidationResult<Uri> ValidateWebViewNavigationUri(
        string? raw,
        bool allowAboutBlank = true,
        Uri? blockedHostOrigin = null)
    {
        var baseCheck = ParseStrictUri(raw, MaxUriLength);
        if (!baseCheck.IsValid || baseCheck.Value is null)
        {
            return baseCheck;
        }

        var uri = baseCheck.Value;
        if (allowAboutBlank && IsAboutBlank(uri))
        {
            return BoundaryValidationResult<Uri>.Ok(uri);
        }

        if (uri.Scheme is not ("http" or "https"))
        {
            return BoundaryValidationResult<Uri>.Fail($"Disallowed WebView2 navigation scheme '{uri.Scheme}'.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return BoundaryValidationResult<Uri>.Fail("Embedded credentials in URLs are not permitted.");
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            return BoundaryValidationResult<Uri>.Fail("Navigation URL must include a host.");
        }

        if (blockedHostOrigin is not null && IsSameHostOriginOrLoopbackAlias(uri, blockedHostOrigin))
        {
            return BoundaryValidationResult<Uri>.Fail("Embedded browser cannot navigate to the local Misi Host origin.");
        }

        return BoundaryValidationResult<Uri>.Ok(uri);
    }

    /// <summary>
    /// Validates a navigation target inside the dedicated Host WebView2 window, confining it
    /// strictly to the loopback Misi Host origin (scheme, host, port) with no embedded credentials.
    /// </summary>
    public static BoundaryValidationResult<Uri> ValidateHostClientNavigationUri(
        string? raw,
        Uri hostOrigin,
        bool allowAboutBlank = false)
    {
        ArgumentNullException.ThrowIfNull(hostOrigin);
        if (!hostOrigin.IsAbsoluteUri || hostOrigin.Scheme is not ("http" or "https") || !hostOrigin.IsLoopback)
        {
            return BoundaryValidationResult<Uri>.Fail("Host origin must be an absolute loopback http/https URI.");
        }

        var baseCheck = ParseStrictUri(raw, MaxUriLength);
        if (!baseCheck.IsValid || baseCheck.Value is null)
        {
            return baseCheck;
        }

        var uri = baseCheck.Value;
        if (allowAboutBlank && IsAboutBlank(uri))
        {
            return BoundaryValidationResult<Uri>.Ok(uri);
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return BoundaryValidationResult<Uri>.Fail("Embedded credentials in URLs are not permitted.");
        }

        if (!uri.Scheme.Equals(hostOrigin.Scheme, StringComparison.OrdinalIgnoreCase)
            || !uri.Host.Equals(hostOrigin.Host, StringComparison.OrdinalIgnoreCase)
            || uri.Port != hostOrigin.Port)
        {
            return BoundaryValidationResult<Uri>.Fail("Host WebView2 navigation is restricted to the local Host origin.");
        }

        return BoundaryValidationResult<Uri>.Ok(uri);
    }

    /// <summary>
    /// Default-deny policy for WebView2 <c>PermissionRequested</c>.
    /// </summary>
    public static bool ShouldAllowWebViewPermission(string? permissionKindName) => false;

    /// <summary>
    /// Validates a URI before passing it to OS external launch APIs (<c>Launcher.LaunchUriAsync</c>).
    /// Rejects <c>file:</c>, UNC, dangerous Windows protocol handlers, embedded credentials,
    /// control characters, and backslashes.
    /// </summary>
    public static BoundaryValidationResult<Uri> ValidateExternalOpenUri(
        string? raw,
        bool requireHttps = false,
        bool allowLoopbackHttp = true,
        bool allowMailto = false)
    {
        var baseCheck = ParseStrictUri(raw, MaxUriLength);
        if (!baseCheck.IsValid || baseCheck.Value is null)
        {
            return baseCheck;
        }

        var uri = baseCheck.Value;

        if (allowMailto && uri.Scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host))
            {
                return BoundaryValidationResult<Uri>.Fail("mailto URI must contain a recipient address.");
            }
            return BoundaryValidationResult<Uri>.Ok(uri);
        }

        if (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                return BoundaryValidationResult<Uri>.Fail("Embedded credentials in external URLs are not permitted.");
            }
            if (string.IsNullOrWhiteSpace(uri.Host))
            {
                return BoundaryValidationResult<Uri>.Fail("External URL must include a host.");
            }
            return BoundaryValidationResult<Uri>.Ok(uri);
        }

        if (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                return BoundaryValidationResult<Uri>.Fail("Embedded credentials in external URLs are not permitted.");
            }
            if (string.IsNullOrWhiteSpace(uri.Host))
            {
                return BoundaryValidationResult<Uri>.Fail("External URL must include a host.");
            }
            if (requireHttps && !(allowLoopbackHttp && uri.IsLoopback))
            {
                return BoundaryValidationResult<Uri>.Fail("HTTPS is required for non-loopback external URLs.");
            }
            return BoundaryValidationResult<Uri>.Ok(uri);
        }

        return BoundaryValidationResult<Uri>.Fail($"Disallowed external URI scheme '{uri.Scheme}'.");
    }

    /// <summary>
    /// Validates a remote MCP connector, plugin market index, or skill market source URL.
    /// Allows <c>https://</c> (and loopback <c>http://</c> when <paramref name="allowLoopbackHttp"/> is true).
    /// </summary>
    public static BoundaryValidationResult<Uri> ValidateRemoteServiceUri(
        string? raw,
        bool allowLoopbackHttp = true)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return BoundaryValidationResult<Uri>.Fail("Service URL is required.");
        }

        if (raw.Trim().Length > MaxServiceUriLength)
        {
            return BoundaryValidationResult<Uri>.Fail($"Service URL exceeds {MaxServiceUriLength} characters.");
        }

        return ValidateExternalOpenUri(raw, requireHttps: true, allowLoopbackHttp: allowLoopbackHttp, allowMailto: false);
    }

    /// <summary>
    /// Validates a remote service display name (e.g. MCP connector name).
    /// </summary>
    public static BoundaryValidationResult<string> ValidateServiceDisplayName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return BoundaryValidationResult<string>.Fail("Service name is required.");
        }

        var trimmed = raw.Trim();
        if (trimmed.Length > MaxServiceNameLength)
        {
            return BoundaryValidationResult<string>.Fail($"Service name exceeds {MaxServiceNameLength} characters.");
        }

        if (ContainsControlChars(trimmed))
        {
            return BoundaryValidationResult<string>.Fail("Service name cannot contain control characters.");
        }

        return BoundaryValidationResult<string>.Ok(trimmed);
    }

    /// <summary>
    /// Validates a local directory path before creating or opening it with the OS shell.
    /// Rejects UNC paths (<c>\servershare</c>), Win32 device paths (<c>\?</c>, <c>\.</c>),
    /// relative paths, <c>..</c> traversal segments, control characters, and reparse points / symlinks.
    /// When <paramref name="requireExists"/> is true, verifies the directory already exists on disk.
    /// </summary>
    public static BoundaryValidationResult<string> ValidateSafeLocalDirectoryOpen(
        string? rawPath,
        string? allowedRootDirectory = null,
        bool requireExists = true)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return BoundaryValidationResult<string>.Fail("Directory path is empty.");
        }

        var trimmed = rawPath.Trim();
        if (trimmed.Length > MaxLocalPathLength)
        {
            return BoundaryValidationResult<string>.Fail($"Directory path exceeds {MaxLocalPathLength} characters.");
        }

        if (ContainsControlChars(trimmed))
        {
            return BoundaryValidationResult<string>.Fail("Directory path contains control characters.");
        }

        if (IsUncOrDevicePath(trimmed))
        {
            return BoundaryValidationResult<string>.Fail("UNC and Win32 device paths are not permitted.");
        }

        if (HasDotDotSegment(trimmed))
        {
            return BoundaryValidationResult<string>.Fail("Directory path cannot contain parent traversal ('..') segments.");
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            return BoundaryValidationResult<string>.Fail("Directory path must be fully qualified.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return BoundaryValidationResult<string>.Fail("Directory path is invalid.");
        }

        if (IsUncOrDevicePath(fullPath))
        {
            return BoundaryValidationResult<string>.Fail("Resolved path is a UNC or device path.");
        }

        string? fullRoot = null;
        if (!string.IsNullOrWhiteSpace(allowedRootDirectory))
        {
            var rootTrimmed = allowedRootDirectory.Trim();
            if (ContainsControlChars(rootTrimmed) || IsUncOrDevicePath(rootTrimmed) || HasDotDotSegment(rootTrimmed) || !Path.IsPathFullyQualified(rootTrimmed))
            {
                return BoundaryValidationResult<string>.Fail("Allowed root directory is invalid.");
            }

            try
            {
                fullRoot = TrimTrailingSeparators(Path.GetFullPath(rootTrimmed));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return BoundaryValidationResult<string>.Fail("Allowed root directory is invalid.");
            }

            var normalizedTarget = TrimTrailingSeparators(fullPath);
            if (!IsSameOrUnderDirectory(normalizedTarget, fullRoot))
            {
                return BoundaryValidationResult<string>.Fail("Directory path is outside the allowed root directory.");
            }
        }

        if (requireExists && !Directory.Exists(fullPath))
        {
            return BoundaryValidationResult<string>.Fail("Directory does not exist.");
        }

        if (HasReparsePointInPath(fullPath, fullRoot))
        {
            return BoundaryValidationResult<string>.Fail("Directory path or one of its ancestors is a symbolic link or reparse point.");
        }

        return BoundaryValidationResult<string>.Ok(fullPath);
    }

    /// <summary>
    /// Validates SSH target fields to prevent OpenSSH option injection (e.g. <c>-oProxyCommand=...</c>)
    /// and Unicode homoglyph / control character smuggling.
    /// </summary>
    public static BoundaryValidationResult<(string Host, string User, int Port)> ValidateSshTarget(
        string? host,
        string? user,
        int port)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return BoundaryValidationResult<(string, string, int)>.Fail("SSH host is required.");
        }

        var trimmedHost = host.Trim();
        if (trimmedHost.Length > MaxSshHostLength)
        {
            return BoundaryValidationResult<(string, string, int)>.Fail($"SSH host exceeds {MaxSshHostLength} characters.");
        }

        if (trimmedHost[0] == '-' || ContainsControlChars(trimmedHost) || !IsAsciiOnly(trimmedHost))
        {
            return BoundaryValidationResult<(string, string, int)>.Fail("SSH host must be an ASCII hostname or IP address not starting with '-'.");
        }

        if (Uri.CheckHostName(trimmedHost) == UriHostNameType.Unknown)
        {
            return BoundaryValidationResult<(string, string, int)>.Fail("SSH host is not a valid hostname or IP address.");
        }

        var trimmedUser = (user ?? string.Empty).Trim();
        if (trimmedUser.Length > MaxSshUserLength)
        {
            return BoundaryValidationResult<(string, string, int)>.Fail($"SSH user exceeds {MaxSshUserLength} characters.");
        }

        if (trimmedUser.Length > 0)
        {
            if (trimmedUser[0] == '-' || !IsValidAsciiSshUser(trimmedUser))
            {
                return BoundaryValidationResult<(string, string, int)>.Fail("SSH user must contain only ASCII letters, digits, '_', '-', '.' and cannot start with '-'.");
            }
        }

        if (port is < 1 or > 65535)
        {
            return BoundaryValidationResult<(string, string, int)>.Fail("SSH port must be between 1 and 65535.");
        }

        return BoundaryValidationResult<(string, string, int)>.Ok((trimmedHost, trimmedUser, port));
    }

    /// <summary>
    /// Builds an argv array for OpenSSH <c>ssh.exe</c> with explicit <c>--</c> option termination
    /// before the target host.
    /// </summary>
    public static IReadOnlyList<string> BuildSafeSshArguments(string host, string user, int port)
    {
        var validated = ValidateSshTarget(host, user, port);
        if (!validated.IsValid)
        {
            throw new ArgumentException(validated.Error ?? "Invalid SSH target.");
        }

        var (safeHost, safeUser, safePort) = validated.Value;
        var args = new List<string>(6)
        {
            "-p",
            safePort.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };

        if (safeUser.Length > 0)
        {
            args.Add("-l");
            args.Add(safeUser);
        }

        args.Add("--");
        args.Add(safeHost);
        return args;
    }

    private static BoundaryValidationResult<Uri> ParseStrictUri(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return BoundaryValidationResult<Uri>.Fail("URI is empty.");
        }

        var trimmed = raw.Trim();
        if (trimmed.Length > maxLength)
        {
            return BoundaryValidationResult<Uri>.Fail($"URI exceeds {maxLength} characters.");
        }

        if (ContainsDisallowedUriCharacters(trimmed))
        {
            return BoundaryValidationResult<Uri>.Fail("URI contains disallowed control characters or backslashes.");
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return BoundaryValidationResult<Uri>.Fail("URI is not a valid absolute URI.");
        }

        return BoundaryValidationResult<Uri>.Ok(uri);
    }

    private static bool IsAboutBlank(Uri uri) =>
        uri.Scheme.Equals("about", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.Equals("blank", StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrEmpty(uri.Query);

    private static bool IsSameHostOriginOrLoopbackAlias(Uri candidate, Uri hostOrigin)
    {
        if (candidate.Port != hostOrigin.Port)
        {
            return false;
        }

        if (candidate.Host.Equals(hostOrigin.Host, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return hostOrigin.IsLoopback && candidate.IsLoopback;
    }

    private static bool HasExplicitSchemePrefix(string text)
    {
        var colon = text.IndexOf(':');
        if (colon <= 0)
        {
            return false;
        }

        var slash = text.IndexOf('/');
        if (slash >= 0 && slash < colon)
        {
            return false;
        }

        // Distinguish host:port (e.g. "example.com:8443/path" or "localhost:3000") from URI schemes ("javascript:...", "file:...", "ms-settings:...").
        var afterColon = text[(colon + 1)..];
        var portEnd = afterColon.IndexOfAny(['/', '?', '#']);
        var portPart = portEnd >= 0 ? afterColon[..portEnd] : afterColon;
        if (portPart.Length > 0 && portPart.Length <= 5 && portPart.All(char.IsAsciiDigit))
        {
            var hostPart = text[..colon];
            if (hostPart.Contains('.', StringComparison.Ordinal)
                || hostPart.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return SchemePrefixRegex().IsMatch(text[..colon]);
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]*$")]
    private static partial Regex SchemePrefixRegex();

    private static bool ContainsDisallowedUriCharacters(string text)
    {
        foreach (var ch in text)
        {
            if (ch < 0x20 || ch == 0x7F || ch == '\\')
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainsControlChars(string text)
    {
        foreach (var ch in text)
        {
            if (ch < 0x20 || ch == 0x7F)
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsAsciiOnly(string text)
    {
        foreach (var ch in text)
        {
            if (ch > 0x7F)
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsValidAsciiSshUser(string text)
    {
        foreach (var ch in text)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.'))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsUncOrDevicePath(string path)
    {
        if (path.StartsWith("\\\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal)
            || path.StartsWith("\\\\?\\", StringComparison.Ordinal)
            || path.StartsWith("\\\\.\\", StringComparison.Ordinal))
        {
            return true;
        }
        return false;
    }

    private static bool HasDotDotSegment(string path)
    {
        foreach (var segment in path.Split(['\\', '/'], StringSplitOptions.None))
        {
            if (segment == "..")
            {
                return true;
            }
        }
        return false;
    }

    private static string TrimTrailingSeparators(string path)
    {
        var root = Path.GetPathRoot(path);
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(trimmed) && !string.IsNullOrEmpty(root))
        {
            return root;
        }
        return trimmed;
    }

    private static bool IsSameOrUnderDirectory(string candidate, string root)
    {
        if (candidate.Equals(root, PathComparison))
        {
            return true;
        }

        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, PathComparison);
    }

    private static bool HasReparsePointInPath(string fullPath, string? stopAtRoot)
    {
        var current = TrimTrailingSeparators(fullPath);
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(current) || File.Exists(current))
            {
                var attrs = File.GetAttributes(current);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }
            }

            if (stopAtRoot is not null && current.Equals(stopAtRoot, PathComparison))
            {
                break;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || parent.Equals(current, PathComparison))
            {
                break;
            }
            current = TrimTrailingSeparators(parent);
        }

        return false;
    }
}
