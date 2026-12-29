namespace Misi.Native.Core.Experience;

/// <summary>A storage item offered by a drop operation.</summary>
/// <param name="Path">Local filesystem path reported by the shell, if any.</param>
/// <param name="IsFolder">True when the shell reports the item as a folder.</param>
public sealed record DroppedItemCandidate(string? Path, bool IsFolder);

public enum DropRejectReason
{
    EmptyPath,
    ControlCharacter,
    NotLocalPath,
    Missing,
    Directory,
    SymbolicLink,
    TooLarge,
    TooMany,
    Duplicate,
}

public sealed record DroppedItemRejection(string DisplayName, DropRejectReason Reason);

public sealed record DroppedFileValidationResult(
    IReadOnlyList<string> Accepted,
    IReadOnlyList<DroppedItemRejection> Rejected)
{
    public bool HasRejections => Rejected.Count > 0;
}

/// <summary>
/// Validates files dropped onto the composer before they enter the attachment pipeline.
/// Regular local files only: rejects empty/control-character/non-local paths, folders,
/// symbolic links (including reparse points), missing files, oversized files, duplicates,
/// and anything beyond the attachment count limit.
/// </summary>
public static class DroppedFileValidator
{
    /// <summary>Per-file size ceiling for dropped attachments (512 MiB).</summary>
    public const long DefaultMaxFileBytes = 512L * 1024 * 1024;

    /// <summary>Maximum number of attachments on one draft, including already attached items.</summary>
    public const int DefaultMaxAttachments = 20;

    private const int MaxDisplayNameLength = 60;

    public static DroppedFileValidationResult Validate(
        IEnumerable<DroppedItemCandidate>? candidates,
        IEnumerable<string>? existingAttachments = null,
        long maxFileBytes = DefaultMaxFileBytes,
        int maxAttachments = DefaultMaxAttachments)
    {
        var accepted = new List<string>();
        var rejected = new List<DroppedItemRejection>();
        if (candidates is null) return new DroppedFileValidationResult(accepted, rejected);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        if (existingAttachments is not null)
        {
            foreach (var existing in existingAttachments)
            {
                if (string.IsNullOrEmpty(existing)) continue;
                count++;
                seen.Add(NormalizeForCompare(existing));
            }
        }

        foreach (var candidate in candidates)
        {
            var raw = candidate?.Path;
            var display = DisplayName(raw);
            if (candidate is null || string.IsNullOrWhiteSpace(raw))
            {
                rejected.Add(new DroppedItemRejection(display, DropRejectReason.EmptyPath));
                continue;
            }
            if (raw.Any(c => char.IsControl(c) || c == '"'))
            {
                rejected.Add(new DroppedItemRejection(display, DropRejectReason.ControlCharacter));
                continue;
            }
            if (!IsLocalFullyQualified(raw))
            {
                rejected.Add(new DroppedItemRejection(display, DropRejectReason.NotLocalPath));
                continue;
            }

            string full;
            try { full = Path.GetFullPath(raw); }
            catch (Exception)
            {
                rejected.Add(new DroppedItemRejection(display, DropRejectReason.NotLocalPath));
                continue;
            }
            if (!IsLocalFullyQualified(full))
            {
                rejected.Add(new DroppedItemRejection(display, DropRejectReason.NotLocalPath));
                continue;
            }
            display = DisplayName(full);

            FileAttributes attributes;
            try { attributes = File.GetAttributes(full); }
            catch (Exception)
            {
                rejected.Add(new DroppedItemRejection(display, DropRejectReason.Missing));
                continue;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0 || IsLink(full))
            {
                rejected.Add(new DroppedItemRejection(display, DropRejectReason.SymbolicLink));
                continue;
            }
            if (candidate.IsFolder || (attributes & FileAttributes.Directory) != 0)
            {
                rejected.Add(new DroppedItemRejection(display, DropRejectReason.Directory));
                continue;
            }

            long length;
            try { length = new FileInfo(full).Length; }
            catch (Exception)
            {
                rejected.Add(new DroppedItemRejection(display, DropRejectReason.Missing));
                continue;
            }
            if (length > maxFileBytes)
            {
                rejected.Add(new DroppedItemRejection(display, DropRejectReason.TooLarge));
                continue;
            }
            if (!seen.Add(NormalizeForCompare(full)))
            {
                rejected.Add(new DroppedItemRejection(display, DropRejectReason.Duplicate));
                continue;
            }
            if (count >= maxAttachments)
            {
                rejected.Add(new DroppedItemRejection(display, DropRejectReason.TooMany));
                continue;
            }

            accepted.Add(full);
            count++;
        }

        return new DroppedFileValidationResult(accepted, rejected);
    }

    /// <summary>Builds a localized one-line summary grouped by rejection reason, or empty when nothing was rejected.</summary>
    public static string FormatRejectionSummary(DroppedFileValidationResult result, AppStrings strings)
    {
        if (result is null || strings is null || result.Rejected.Count == 0) return string.Empty;
        var groups = result.Rejected
            .GroupBy(r => r.Reason)
            .Select(g =>
            {
                var names = g.Select(r => r.DisplayName).Where(n => n.Length > 0).Take(3).ToList();
                var label = strings.Get(ReasonKey(g.Key));
                var suffix = names.Count > 0 ? " (" + string.Join(", ", names) + (g.Count() > names.Count ? ", …" : "") + ")" : "";
                return $"{label} ×{g.Count()}{suffix}";
            });
        return strings.Get(AppStringKeys.DropRejectedHeader) + string.Join("; ", groups);
    }

    public static string ReasonKey(DropRejectReason reason) => reason switch
    {
        DropRejectReason.EmptyPath => AppStringKeys.DropReasonEmpty,
        DropRejectReason.ControlCharacter => AppStringKeys.DropReasonControl,
        DropRejectReason.NotLocalPath => AppStringKeys.DropReasonNotLocal,
        DropRejectReason.Missing => AppStringKeys.DropReasonMissing,
        DropRejectReason.Directory => AppStringKeys.DropReasonDirectory,
        DropRejectReason.SymbolicLink => AppStringKeys.DropReasonLink,
        DropRejectReason.TooLarge => AppStringKeys.DropReasonTooLarge,
        DropRejectReason.TooMany => AppStringKeys.DropReasonTooMany,
        DropRejectReason.Duplicate => AppStringKeys.DropReasonDuplicate,
        _ => AppStringKeys.DropReasonMissing,
    };

    /// <summary>Checks whether a path is a fully qualified local path on the current operating system.</summary>
    public static bool IsLocalFullyQualified(string? path) =>
        IsLocalFullyQualified(path, OperatingSystem.IsWindows());

    /// <summary>
    /// Accepts drive-letter absolute paths everywhere, and Unix absolute paths only outside Windows.
    /// UNC/network paths, device and extended paths, and relative paths are rejected.
    /// </summary>
    public static bool IsLocalFullyQualified(string? path, bool isWindows)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        if (path.Length >= 3
            && char.IsAsciiLetter(path[0])
            && path[1] == ':'
            && (path[2] == '\\' || path[2] == '/'))
        {
            return true;
        }

        if (isWindows) return false;
        return path[0] == '/' && (path.Length == 1 || path[1] is not ('/' or '\\'));
    }

    private static bool IsLink(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null || new DirectoryInfo(path).LinkTarget is not null;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static string NormalizeForCompare(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, '/'); }
        catch (Exception) { return path.TrimEnd('\\', '/'); }
    }

    private static string DisplayName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        string name;
        try { name = Path.GetFileName(path.TrimEnd('\\', '/')); }
        catch (Exception) { name = string.Empty; }
        name = new string(name.Where(c => !char.IsControl(c)).ToArray());
        return name.Length > MaxDisplayNameLength ? name[..MaxDisplayNameLength] + "…" : name;
    }
}
