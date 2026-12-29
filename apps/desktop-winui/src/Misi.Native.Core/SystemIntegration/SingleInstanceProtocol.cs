using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Misi.Native.Core.SystemIntegration;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SingleInstanceCommandKind
{
    Activate,
    OpenDeepLink,
    NewTask,
}

public sealed record SingleInstanceMessage(
    SingleInstanceCommandKind Kind,
    string? DeepLinkUri = null,
    DateTimeOffset? TimestampUtc = null);

/// <summary>
/// Wire codec and scoping helper for single-instance named pipe forwarding.
/// Enforces strict payload bounds and deep-link validation on both encode and decode.
/// </summary>
public static class SingleInstanceProtocol
{
    public const int MaxPayloadBytes = 4096;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string ComputeScopeHash(string? profileDir, string? userIdentifier = null)
    {
        var user = string.IsNullOrWhiteSpace(userIdentifier)
            ? $"{Environment.UserDomainName}\\{Environment.UserName}"
            : userIdentifier.Trim();
        var profile = string.IsNullOrWhiteSpace(profileDir)
            ? "default"
            : Path.GetFullPath(profileDir.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var input = $"{user.ToUpperInvariant()}|{profile.ToUpperInvariant()}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    public static string GetMutexName(string? profileDir, string? userIdentifier = null)
        => $"Local\\Misi.Native.SingleInstance.{ComputeScopeHash(profileDir, userIdentifier)}";

    public static string GetPipeName(string? profileDir, string? userIdentifier = null)
        => $"Misi.Native.SingleInstance.{ComputeScopeHash(profileDir, userIdentifier)}";

    public static string Serialize(SingleInstanceMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        ValidateMessage(message, out var normalized);
        var json = JsonSerializer.Serialize(normalized, JsonOptions);
        if (Encoding.UTF8.GetByteCount(json) > MaxPayloadBytes)
        {
            throw new InvalidOperationException($"Single-instance payload exceeds {MaxPayloadBytes} bytes.");
        }
        return json;
    }

    public static bool TryDeserialize(string? json, out SingleInstanceMessage? message, out string? error)
    {
        message = null;
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "Single-instance message is empty.";
            return false;
        }

        if (Encoding.UTF8.GetByteCount(json) > MaxPayloadBytes)
        {
            error = $"Single-instance payload exceeds {MaxPayloadBytes} bytes.";
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<SingleInstanceMessage>(json, JsonOptions);
            if (parsed is null)
            {
                error = "Single-instance message could not be parsed.";
                return false;
            }

            if (!Enum.IsDefined(parsed.Kind))
            {
                error = "Unknown single-instance command kind.";
                return false;
            }

            if (parsed.Kind == SingleInstanceCommandKind.OpenDeepLink)
            {
                if (!DeepLinkRouter.TryParse(parsed.DeepLinkUri, out var route, out var routeError) || route is null)
                {
                    error = routeError ?? "Invalid deep link URI.";
                    return false;
                }
                message = parsed with { DeepLinkUri = route.NormalizedUri };
                return true;
            }

            if (!string.IsNullOrEmpty(parsed.DeepLinkUri))
            {
                error = "DeepLinkUri is only permitted for OpenDeepLink messages.";
                return false;
            }

            message = parsed;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON payload: {ex.Message}";
            return false;
        }
    }

    private static void ValidateMessage(SingleInstanceMessage message, out SingleInstanceMessage normalized)
    {
        if (!Enum.IsDefined(message.Kind))
        {
            throw new ArgumentOutOfRangeException(nameof(message), "Unknown single-instance command kind.");
        }

        if (message.Kind == SingleInstanceCommandKind.OpenDeepLink)
        {
            if (!DeepLinkRouter.TryParse(message.DeepLinkUri, out var route, out var error) || route is null)
            {
                throw new ArgumentException(error ?? "Invalid deep link URI.", nameof(message));
            }
            normalized = message with
            {
                DeepLinkUri = route.NormalizedUri,
                TimestampUtc = message.TimestampUtc ?? DateTimeOffset.UtcNow,
            };
            return;
        }

        if (!string.IsNullOrEmpty(message.DeepLinkUri))
        {
            throw new ArgumentException("DeepLinkUri is only permitted for OpenDeepLink messages.", nameof(message));
        }

        normalized = message with { TimestampUtc = message.TimestampUtc ?? DateTimeOffset.UtcNow };
    }
}
