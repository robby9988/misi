using System.Collections.ObjectModel;

namespace Misi.Native.Core.Protocol;

/// <summary>
/// Minimal in-place reconciler for <see cref="ObservableCollection{T}"/> keyed by <c>SessionId</c>
/// so <c>ListView</c> containers are preserved when session summaries refresh.
/// </summary>
public static class SessionListDiff
{
    /// <summary>
    /// Updates <paramref name="target"/> in place to match <paramref name="desired"/>.
    /// Returns <c>true</c> if any item was inserted, removed, moved, or replaced.
    /// </summary>
    public static bool Reconcile(ObservableCollection<SessionSummaryItem> target, IReadOnlyList<SessionSummaryItem> desired)
    {
        if (IsIdentical(target, desired)) return false;

        if (desired.Count == 0)
        {
            target.Clear();
            return true;
        }

        var desiredIds = new HashSet<string>(desired.Count, StringComparer.Ordinal);
        for (var i = 0; i < desired.Count; i++) desiredIds.Add(desired[i].SessionId);

        // Remove entries no longer present in desired (back-to-front to minimize shifting).
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!desiredIds.Contains(target[i].SessionId))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var next = desired[i];
            if (i < target.Count && string.Equals(target[i].SessionId, next.SessionId, StringComparison.Ordinal))
            {
                if (target[i] != next) target[i] = next;
                continue;
            }

            var existingIndex = FindIndex(target, i + 1, next.SessionId);
            if (existingIndex >= 0)
            {
                target.Move(existingIndex, i);
                if (target[i] != next) target[i] = next;
            }
            else
            {
                target.Insert(i, next);
            }
        }

        while (target.Count > desired.Count)
        {
            target.RemoveAt(target.Count - 1);
        }

        return true;
    }

    private static bool IsIdentical(ObservableCollection<SessionSummaryItem> target, IReadOnlyList<SessionSummaryItem> desired)
    {
        if (target.Count != desired.Count) return false;
        for (var i = 0; i < desired.Count; i++)
        {
            if (target[i] != desired[i]) return false;
        }
        return true;
    }

    private static int FindIndex(ObservableCollection<SessionSummaryItem> list, int startIndex, string sessionId)
    {
        for (var i = startIndex; i < list.Count; i++)
        {
            if (string.Equals(list[i].SessionId, sessionId, StringComparison.Ordinal)) return i;
        }
        return -1;
    }
}
