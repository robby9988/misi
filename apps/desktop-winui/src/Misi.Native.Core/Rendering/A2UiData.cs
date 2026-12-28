using System.Globalization;
using System.Text.Json.Nodes;

namespace Misi.Native.Core.Rendering;

/// <summary>JSON Pointer paths and transactional A2UI model edits, including list item scopes.</summary>
public static class A2UiData
{
    public static string? Resolve(string? path, string? scope = null)
    {
        if (path is null) return null;
        if (scope is not null && path == ".") path = scope;
        else if (scope is not null && path.StartsWith("./") && path.Length > 2)
            path = scope.TrimEnd('/') + path[1..];
        if (path is "" or "/") return path;
        if (!path.StartsWith('/')) return null;
        foreach (var segment in path[1..].Split('/'))
        {
            if (segment is "__proto__" or "constructor" or "prototype") return null;
            for (var i = 0; i < segment.Length; i++)
                if (segment[i] == '~' && (++i == segment.Length || segment[i] is not ('0' or '1'))) return null;
        }
        return path;
    }

    private static string[] Members(string path) => path is "" or "/" ? [] :
        path[1..].Split('/').Select(s => s.Replace("~1", "/").Replace("~0", "~")).ToArray();

    private static bool Index(string member, out int index) =>
        int.TryParse(member, NumberStyles.None, CultureInfo.InvariantCulture, out index)
        && member == index.ToString(CultureInfo.InvariantCulture);

    public static bool TryRead(JsonNode? node, string? path, out JsonNode? value)
    {
        value = null;
        if (Resolve(path) is not string absolute) return false;
        foreach (var member in Members(absolute))
        {
            if (node is JsonObject obj && obj.TryGetPropertyValue(member, out var next)) node = next;
            else if (node is JsonArray array && Index(member, out var index) && index < array.Count) node = array[index];
            else return false;
        }
        value = node;
        return true;
    }

    public static JsonNode? Read(JsonNode? node, string? path) => TryRead(node, path, out var value) ? value : null;

    public static JsonObject Patch(JsonObject model, IEnumerable<JsonObject> patches)
    {
        var copy = model.DeepClone().AsObject();
        foreach (var patch in patches)
        {
            var path = Resolve((string?)patch["path"]);
            if (path is null or "" or "/") throw new InvalidDataException("数据路径无效");
            var members = Members(path);
            var remove = patch.ContainsKey("remove");
            JsonNode? parent = copy;
            for (var i = 0; i < members.Length; i++)
            {
                var key = members[i];
                var last = i == members.Length - 1;
                JsonNode? NewValue() => last ? patch["value"]?.DeepClone() :
                    Index(members[i + 1], out _) ? new JsonArray() : new JsonObject();
                if (parent is JsonObject obj)
                {
                    if (last && remove) obj.Remove(key);
                    else if (last || !obj.ContainsKey(key))
                    {
                        if (remove) break;
                        obj[key] = NewValue();
                    }
                    parent = obj[key];
                }
                else if (parent is JsonArray list && Index(key, out var index))
                {
                    if (index >= list.Count && remove) break;
                    if (index > list.Count) throw new InvalidDataException("列表下标越界");
                    if (last && remove) { list.RemoveAt(index); break; }
                    if (index == list.Count) list.Add(NewValue());
                    else if (last) list[index] = NewValue();
                    parent = list[index];
                }
                else throw new InvalidDataException("数据路径与字段类型不符");
            }
        }
        return copy;
    }
}
