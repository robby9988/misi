using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Misi.Native.Core.Host;

/// <summary>
/// Generates and validates the 43-character base64url desktop authentication secret
/// accepted by @deepseek-ai/dsh-host-authentication-desktop.
/// </summary>
public static partial class HostSecret
{
    public const string CookieName = "dsh-desktop-session";

    [GeneratedRegex("^[A-Za-z0-9_-]{43}$", RegexOptions.CultureInvariant)]
    private static partial Regex SecretPattern();

    public static string Generate()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return ToBase64Url(bytes);
    }

    public static bool IsValid(string? candidate)
    {
        if (string.IsNullOrEmpty(candidate) || !SecretPattern().IsMatch(candidate))
        {
            return false;
        }

        try
        {
            var decoded = FromBase64Url(candidate);
            return decoded.Length == 32 && string.Equals(ToBase64Url(decoded), candidate, StringComparison.Ordinal);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string ToBase64Url(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static byte[] FromBase64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        var mod = padded.Length % 4;
        if (mod != 0)
        {
            padded = padded.PadRight(padded.Length + (4 - mod), '=');
        }

        return Convert.FromBase64String(padded);
    }
}
