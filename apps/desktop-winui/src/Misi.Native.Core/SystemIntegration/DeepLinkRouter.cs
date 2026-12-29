using System.Text.RegularExpressions;

namespace Misi.Native.Core.SystemIntegration;

public enum DeepLinkActionKind
{
    Open,
    NewTask,
    OpenSession,
    OpenSettings,
    OpenAccount,
}

public sealed record DeepLinkRoute(
    DeepLinkActionKind Kind,
    string NormalizedUri,
    string? SessionId = null);

/// <summary>
/// Strict whitelist parser and router for <c>misi://</c> (and legacy <c>dsh://open</c>) deep links.
/// Rejects unknown schemes, userinfo, ports, backslashes, path traversal, control characters,
/// and oversized URIs so untrusted external protocol activations cannot reach unexpected code paths.
/// </summary>
public static partial class DeepLinkRouter
{
    public const int MaxUriLength = 2048;

    [GeneratedRegex("^[A-Za-z0-9._-]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeSessionIdRegex();

    public static bool TryParse(string? rawUri, out DeepLinkRoute? route, out string? error)
    {
        route = null;
        error = null;

        if (string.IsNullOrWhiteSpace(rawUri))
        {
            error = "Deep link URI is empty.";
            return false;
        }

        foreach (var ch in rawUri)
        {
            if (char.IsControl(ch))
            {
                error = "Deep link URI contains control characters.";
                return false;
            }
        }

        var trimmed = rawUri.Trim();
        if (trimmed.Length > MaxUriLength)
        {
            error = $"Deep link URI exceeds maximum length of {MaxUriLength} characters.";
            return false;
        }

        if (trimmed.Contains('\\', StringComparison.Ordinal))
        {
            error = "Deep link URI must not contain backslashes.";
            return false;
        }

        var lower = trimmed.ToLowerInvariant();
        if (lower.Contains("..", StringComparison.Ordinal)
            || lower.Contains("%2e", StringComparison.Ordinal)
            || lower.Contains("%2f", StringComparison.Ordinal)
            || lower.Contains("%5c", StringComparison.Ordinal))
        {
            error = "Deep link URI contains disallowed path traversal or encoded separator sequences.";
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            error = "Deep link URI is not a valid absolute URI.";
            return false;
        }

        var scheme = uri.Scheme.ToLowerInvariant();
        if (scheme is not ("misi" or "dsh"))
        {
            error = $"Unsupported deep link scheme '{uri.Scheme}'.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "Deep link URI must not contain userinfo.";
            return false;
        }

        if (!uri.IsDefaultPort && uri.Port >= 0)
        {
            error = "Deep link URI must not specify a port.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            error = "Deep link URI must not contain query parameters or fragments.";
            return false;
        }

        var host = uri.Host.ToLowerInvariant();
        var segments = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // Legacy dsh:// compatibility is intentionally restricted to dsh://open only.
        if (scheme == "dsh")
        {
            if (host == "open" && segments.Length == 0)
            {
                route = new DeepLinkRoute(DeepLinkActionKind.Open, "misi://open");
                return true;
            }

            error = "Legacy dsh:// scheme only supports dsh://open.";
            return false;
        }

        switch (host)
        {
            case "open":
                if (segments.Length != 0)
                {
                    error = "misi://open does not accept path segments.";
                    return false;
                }
                route = new DeepLinkRoute(DeepLinkActionKind.Open, "misi://open");
                return true;

            case "new":
                if (segments.Length != 0)
                {
                    error = "misi://new does not accept path segments.";
                    return false;
                }
                route = new DeepLinkRoute(DeepLinkActionKind.NewTask, "misi://new");
                return true;

            case "settings":
                if (segments.Length != 0)
                {
                    error = "misi://settings does not accept path segments.";
                    return false;
                }
                route = new DeepLinkRoute(DeepLinkActionKind.OpenSettings, "misi://settings");
                return true;

            case "account":
                if (segments.Length != 0)
                {
                    error = "misi://account does not accept path segments.";
                    return false;
                }
                route = new DeepLinkRoute(DeepLinkActionKind.OpenAccount, "misi://account");
                return true;

            case "session":
                if (segments.Length != 1)
                {
                    error = "misi://session requires exactly one session id segment.";
                    return false;
                }
                var sessionId = segments[0];
                if (!SafeSessionIdRegex().IsMatch(sessionId))
                {
                    error = "Deep link session id contains invalid characters.";
                    return false;
                }
                route = new DeepLinkRoute(DeepLinkActionKind.OpenSession, $"misi://session/{sessionId}", sessionId);
                return true;

            default:
                error = $"Unknown deep link route '{host}'.";
                return false;
        }
    }

    public static string? ExtractCandidateFromArgs(IEnumerable<string>? args)
    {
        if (args is null) return null;
        foreach (var raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var trimmed = raw.Trim();
            if (trimmed.StartsWith("-", StringComparison.Ordinal)) continue;
            if (trimmed.StartsWith("misi://", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("dsh://", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }
        }
        return null;
    }
}
