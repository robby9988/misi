using System.Text.Json;

namespace Misi.Native.Core.Kernel;

/// <summary>Reads listing-only title hints without opening the Host's writable storage.</summary>
public sealed class SessionProjectionCacheReader(string homeDir)
{
    private readonly string directory = Path.Combine(homeDir, "storages", "session_projcache", "sessions");

    public string? ReadTitle(KernelHeader header)
    {
        if (string.IsNullOrEmpty(header.Id) ||
            header.Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))) return null;

        try
        {
            using var file = File.Open(Path.Combine(directory, header.Id + ".json"),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(file);
            var root = document.RootElement;
            if (root.GetProperty("version").GetInt32() is < 3 or > 7) return null;
            var record = root.GetProperty("record");
            var identity = record.GetProperty("identity");
            if (identity.GetProperty("createdAt").GetInt64() != header.CreatedAt) return null;
            var cwd = identity.TryGetProperty("cwd", out var path) ? path.GetString() : null;
            var seeded = identity.TryGetProperty("isSeeded", out var flag) &&
                flag.ValueKind != JsonValueKind.Null && flag.GetBoolean();
            if (!string.Equals(cwd, header.Cwd, StringComparison.Ordinal) || seeded != header.IsSeeded) return null;

            // Only listing titles may cross a released predecessor generation.
            var format = identity.GetProperty("formatVersion").GetInt32();
            if (format < 0 || format != header.Version && (header.Version > 4 || format > header.Version)) return null;
            var title = record.GetProperty("rows").GetProperty("title");
            if (title.GetProperty("ver").GetInt32() != 1) return null;
            var value = title.GetProperty("val").GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
