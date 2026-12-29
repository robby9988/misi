using System.Text.Json.Nodes;

namespace Misi.Native.App;

/// <summary>
/// Local state of one A2UI surface. It outlives any single view, so draft patches, tab choices,
/// expansions and table views survive moving a surface between the transcript card, the right side
/// bar and a float window, each of which renders its own visual tree from this state.
/// </summary>
internal sealed class A2UiState
{
    public JsonArray Patches { get; } = [];
    public Dictionary<(string Id, string? Scope), int> Tabs { get; } = [];
    public Dictionary<(string Id, string? Scope), bool> Expanded { get; } = [];
    public Dictionary<(string Id, string? Scope), A2UiView.TableState> Tables { get; } = [];
}
