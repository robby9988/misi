using System.Text.Json;
using System.Text.Json.Nodes;

namespace Misi.Native.Core.Rendering;

/// <summary>One committed surface. UI drafts belong to the window following the Session.</summary>
public sealed record A2UiSurface(string Id, string CatalogId, string Title, string Placement, string Root,
    IReadOnlyDictionary<string, JsonObject> Components, JsonObject Data, string Status, string? CallId,
    int Revision, JsonObject? LastAction)
{
    internal static A2UiSurface Create(JsonObject data) => new(
        (string)data["surfaceId"]!, (string)data["catalogId"]!, (string)data["title"]!,
        (string)data["placement"]!, (string)data["root"]!,
        data["components"]!.AsArray().OfType<JsonObject>().ToDictionary(item => (string)item["id"]!),
        data["dataModel"]!.AsObject(),
        (string?)data["status"] ?? ((bool?)data["waitForAction"] == true ? "awaiting_action" : "active"),
        (string?)data["callId"], (int?)data["revision"] ?? 1, data["lastAction"] as JsonObject);

    internal A2UiSurface Update(JsonObject change)
    {
        var components = Components;
        if (change["components"] is JsonArray updates)
        {
            var merged = (bool?)change["replaceComponents"] == true
                ? new Dictionary<string, JsonObject>() : new Dictionary<string, JsonObject>(Components);
            foreach (var component in updates.OfType<JsonObject>()) merged[(string)component["id"]!] = component;
            components = merged;
        }
        var model = change["replaceDataModel"] as JsonObject ?? Data;
        if (change["dataPatches"] is JsonArray patches)
            model = A2UiData.Patch(model, patches.OfType<JsonObject>());
        var call = (string?)change["callId"];
        return this with
        {
            Components = components, Data = model, Revision = Revision + 1,
            Root = (string?)change["root"] ?? Root, Title = (string?)change["title"] ?? Title,
            Placement = (string?)change["placement"] ?? Placement,
            LastAction = change["lastAction"] as JsonObject ?? LastAction,
            CallId = Status == "awaiting_action" ? CallId ?? call : call ?? CallId,
        };
    }
}

/// <summary>Anchors live surfaces to their creation messages, even with a paged opening window.</summary>
internal sealed class A2UiProjection(List<NativeConversationMessage> messages)
{
    private readonly List<NativeConversationMessage> _cards = [];
    private Dictionary<string, A2UiSurface>? _opening;

    public void Begin(JsonElement snapshot)
    {
        _cards.Clear();
        _opening = null;
        if (snapshot.TryGetProperty("projections", out var projections)
            && projections.GetProperty("values").TryGetProperty("a2uiSurfaces", out var view))
            _opening = view.GetProperty("surfaces").EnumerateArray()
                .Select(item => A2UiSurface.Create(item.Deserialize<JsonObject>()!)).ToDictionary(s => s.Id);
    }

    public void Finish()
    {
        if (_opening is null) return;
        var offset = 0;
        foreach (var surface in _opening.Values) Add(surface, offset++);
        _opening = null;
    }

    private void Add(A2UiSurface surface, int? position = null)
    {
        var card = new NativeConversationMessage { Role = MessageRole.Assistant, Surface = surface };
        _cards.Insert(position ?? _cards.Count, card);
        messages.Insert(position ?? messages.Count, card);
        if (_cards.Count <= 64) return;
        var expired = _cards.Find(m => m.Surface!.Status == "closed") ?? _cards[0];
        _cards.Remove(expired);
        messages.Remove(expired);
    }

    public bool Apply(JsonElement ev)
    {
        var kind = ev.GetProperty("type").GetString();
        if (kind is not ("a2ui/create" or "a2ui/update" or "a2ui/delete" or "user/message" or "tool/result"))
            return false;
        var data = ev.GetProperty("data");
        if (kind == "tool/result")
        {
            if (_opening is null && data.TryGetProperty("message", out var message)
                && message.TryGetProperty("toolCallId", out var call))
            {
                var waiting = _cards.Find(m => m.Surface!.Status == "awaiting_action" && m.Surface.CallId == call.GetString());
                if (waiting is not null) waiting.Surface = waiting.Surface! with { Status = "active" };
            }
            return false;
        }
        if (kind == "user/message")
        {
            if (!data.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object
                || !source.TryGetProperty("kind", out var tag) || tag.GetString() != "a2ui-action") return false;
            if (_opening is not null) return true;
            var owner = _cards.Find(m => m.Surface!.Id == source.GetProperty("surfaceId").GetString());
            if (owner?.Surface is not { } current) return false;
            var block = data.GetProperty("content").EnumerateArray().FirstOrDefault(b => b.GetProperty("type").GetString() == "text");
            if (block.ValueKind != JsonValueKind.Object) return false;
            JsonObject? payload;
            try { payload = JsonNode.Parse(block.GetProperty("text").GetString()!) as JsonObject; }
            catch (JsonException) { return false; }
            if (payload is null || A2UiExpressions.Text(payload["kind"]) != "a2ui_user_action"
                || payload.ContainsKey("context") && payload["context"] is not JsonObject) return false;
            owner.Surface = current with
            {
                Status = current.Status == "awaiting_action" ? "active" : current.Status,
                LastAction = new JsonObject
                {
                    ["actionName"] = source.GetProperty("actionName").GetString(),
                    ["sourceComponentId"] = source.GetProperty("sourceComponentId").GetString(),
                    ["context"] = payload["context"]?.DeepClone() ?? new JsonObject(),
                    ["time"] = ev.GetProperty("time").GetInt64(),
                },
            };
            return true;
        }
        var id = data.GetProperty("surfaceId").GetString()!;
        if (_opening is not null)
        {
            if (kind == "a2ui/create" && _opening.Remove(id, out var projected)) Add(projected);
            return true;
        }
        var card = _cards.Find(m => m.Surface!.Id == id);
        if (kind == "a2ui/create")
        {
            var created = A2UiSurface.Create(data.Deserialize<JsonObject>()!);
            if (card is null) Add(created);
            else card.Surface = created;
        }
        else if (card?.Surface is { } surface)
            card.Surface = kind == "a2ui/delete"
                ? surface with { Status = "closed", Revision = surface.Revision + 1 }
                : surface.Update(data.Deserialize<JsonObject>()!);
        return true;
    }
}
