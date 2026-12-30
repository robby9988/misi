using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Misi.Native.Core.Rendering;

/// <summary>Evaluates the built-in catalog's declarative values without running model-supplied code.</summary>
public sealed class A2UiExpressions(JsonObject model, string? scope = null)
{
    private const int MaxExpressionDepth = 12;

    public static string Text(JsonNode? value) => value?.GetValueKind() == JsonValueKind.String
        ? value.GetValue<string>() : value?.ToJsonString() ?? "";

    public static double? Number(JsonNode? value) =>
        value?.GetValueKind() == JsonValueKind.Number &&
        double.TryParse(Text(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    public static bool Truth(JsonNode? node) => node?.GetValueKind() switch
    {
        null or JsonValueKind.False or JsonValueKind.Null => false,
        JsonValueKind.Number => Number(node) != 0,
        JsonValueKind.String => Text(node).Length != 0,
        _ => true,
    };

    public string? Bind(string? path) => A2UiData.Resolve(path, scope);
    public JsonNode? Read(string? path) => A2UiData.Read(model, Bind(path));

    /// <summary>Literal option records and table cells may contain nested dynamic properties.</summary>
    public JsonNode? ResolveProp(JsonNode? node) => ResolveProp(node, 0);

    private JsonNode? ResolveProp(JsonNode? node, int depth)
    {
        if (depth > MaxExpressionDepth) return null;
        if (node is JsonArray array)
            return new JsonArray(array.Select(item => ResolveProp(item, depth + 1)?.DeepClone()).ToArray());
        if (node is not JsonObject obj || obj.Count == 1 && obj.ContainsKey("path")
            || obj.Count == 2 && obj.ContainsKey("call") && obj["args"] is JsonArray)
            return Evaluate(node, depth);
        var result = new JsonObject();
        foreach (var member in obj) result[member.Key] = ResolveProp(member.Value, depth + 1)?.DeepClone();
        return result;
    }

    public JsonNode? Evaluate(JsonNode? expression) => Evaluate(expression, 0);

    /// <summary>
    /// Collects every normalized JSON Pointer path referenced by an A2UI expression.
    /// Returns <c>null</c> only if the expression exceeds depth limits or contains an unresolved path.
    /// </summary>
    public static string[]? CollectReferencedPaths(JsonNode? expression, string? scope = null)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        if (!CollectPathsCore(expression, scope, paths, 0)) return null;
        return paths.Count == 0 ? Array.Empty<string>() : paths.ToArray();
    }

    private static bool CollectPathsCore(JsonNode? expression, string? scope, HashSet<string> paths, int depth)
    {
        if (depth > MaxExpressionDepth) return false;
        if (expression is not JsonObject obj) return true;
        if (obj["path"]?.GetValueKind() == JsonValueKind.String)
        {
            var resolved = A2UiData.Resolve(Text(obj["path"]), scope);
            if (resolved is null) return false;
            paths.Add(resolved);
            return true;
        }
        if (obj["call"] is not null && obj["args"] is JsonArray args)
        {
            foreach (var arg in args)
            {
                if (!CollectPathsCore(arg, scope, paths, depth + 1)) return false;
            }
        }
        return true;
    }

    private JsonNode? Evaluate(JsonNode? expression, int depth)
    {
        if (depth > MaxExpressionDepth) return null;
        if (expression is not JsonObject obj) return expression;
        if (obj["path"]?.GetValueKind() == JsonValueKind.String) return Read(Text(obj["path"]));
        if (obj["call"] is null || obj["args"] is not JsonArray args) return obj;
        return Call(Text(obj["call"]), args.Select(arg => Evaluate(arg, depth + 1)).ToArray());
    }

    private static JsonNode? Finite(double value) => double.IsFinite(value) ? JsonValue.Create(value) : null;

    private static bool Matches(string value, string pattern)
    {
        if (pattern.Length > 128 || value.Length > 1024) return false;
        try { return Regex.IsMatch(value, pattern, RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(50)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static JsonNode? Call(string name, JsonNode?[] args)
    {
        var first = args.ElementAtOrDefault(0);
        var second = args.ElementAtOrDefault(1);
        var third = args.ElementAtOrDefault(2);
        var text = first?.GetValueKind() == JsonValueKind.String ? Text(first) : null;
        var key = second?.GetValueKind() == JsonValueKind.String ? Text(second) : null;
        var list = first as JsonArray;
        var length = text?.Length ?? list?.Count;
        var x = Number(first);
        var y = Number(second);
        var z = Number(third);
        switch (name)
        {
            case "eq": return JsonNode.DeepEquals(first, second);
            case "neq": return !JsonNode.DeepEquals(first, second);
            case "and": return args.All(Truth);
            case "or": return args.Any(Truth);
            case "not": return !Truth(first);
            case "if": return Truth(first) ? second : third;
            case "coalesce": return args.FirstOrDefault(item => item is not null);
            case "concat": return string.Concat(args.Select(Text));
            case "formatString" when text is not null:
                var index = 0;
                return Regex.Replace(text, @"\{(\d*)\}", match =>
                {
                    var digits = match.Groups[1].Value;
                    var position = digits == "" ? index++ : int.TryParse(digits, out var parsed) ? parsed : -1;
                    return position >= 0 && position < args.Length - 1 ? Text(args[position + 1]) : "";
                });
            case "formatNumber" or "formatPercent" when x.HasValue:
                var decimals = args.Length < 2 ? 0 : y;
                if (decimals is not (>= 0 and <= 20) || decimals % 1 != 0) return null;
                return x.Value.ToString((name == "formatPercent" ? "P" : "N") + (int)decimals.Value,
                    CultureInfo.GetCultureInfo("en-US"));
            case "upper": return text?.ToUpperInvariant();
            case "lower": return text?.ToLowerInvariant();
            case "trim": return text?.Trim();
            case "contains" when text is not null && key is not null: return text.Contains(key);
            case "contains" when list is not null: return list.Any(entry => JsonNode.DeepEquals(entry, second));
            case "length": return length;
            case "count": return list?.Count ?? (first as JsonObject)?.Count;
            case "sum" or "avg" when list is not null:
                var numbers = list.Select(Number).OfType<double>().ToArray();
                if (name == "avg" && numbers.Length == 0) return null;
                return Finite(name == "avg" ? numbers.Average() : numbers.Sum());
            case "at" when list is not null && y >= 0 && y < list.Count && y % 1 == 0: return list[(int)y.Value];
            case "at" when first is JsonObject record && key is not null: return record[key];
            case "filterEq" or "filterContains" when list is not null && key is not null:
                var filtered = new JsonArray();
                foreach (var row in list.OfType<JsonObject>())
                {
                    if (!row.TryGetPropertyValue(key, out var value)) continue;
                    if (name == "filterEq" ? JsonNode.DeepEquals(value, third) :
                        value?.GetValueKind() == JsonValueKind.String && third?.GetValueKind() == JsonValueKind.String
                        && Text(value).Contains(Text(third))) filtered.Add(row.DeepClone());
                }
                return filtered;
            case "required": return first is not null && length != 0;
            case "regex": return text is not null && key is not null && Matches(text, key);
            case "email": return text is not null && Matches(text, @"^[^\s@]+@[^\s@]+\.[^\s@]+$");
            case "range": return x >= y && x <= z;
            case "minLength": return length >= y;
            case "maxLength": return length <= y;
            case "min" or "max" when args.Length > 0 && args.All(a => Number(a).HasValue):
                return name == "min" ? args.Min(Number) : args.Max(Number);
        }
        if (x is not double a) return null;
        switch (name)
        {
            case "abs": return Math.Abs(a);
            case "round": return Math.Floor(a + 0.5);
            case "floor": return Math.Floor(a);
            case "ceil": return Math.Ceiling(a);
        }
        if (y is not double b) return null;
        return name switch
        {
            "add" => Finite(a + b), "sub" => Finite(a - b), "mul" => Finite(a * b),
            "div" => Finite(a / b), "mod" => Finite(a % b), "pow" => Finite(Math.Pow(a, b)),
            "clamp" when z is double high && high >= b => Math.Clamp(a, b, high),
            "gt" => a > b, "gte" => a >= b, "lt" => a < b, "lte" => a <= b,
            _ => null,
        };
    }

    private bool TryEvaluate(JsonNode? expression, out JsonNode? result)
    {
        if (expression is JsonObject path && path["path"] is not null)
            return A2UiData.TryRead(model, Bind(Text(path["path"])), out result);
        result = Evaluate(expression);
        return true;
    }

    public IEnumerable<JsonObject> LocalChanges(JsonObject action)
    {
        foreach (var item in action["patches"]!.AsArray().OfType<JsonObject>())
            if (Bind(Text(item["path"])) is string path && TryEvaluate(item["value"], out var value))
                yield return new JsonObject { ["path"] = path, ["value"] = value?.DeepClone() };
    }

    public JsonObject DispatchInput(string surfaceId, string componentId, JsonObject action, JsonArray patches)
    {
        var context = new JsonObject();
        if (action["context"] is JsonObject expressions)
            foreach (var pair in expressions)
                if (TryEvaluate(pair.Value, out var value)) context[pair.Key] = value?.DeepClone();
        if (action["includePaths"] is JsonArray paths)
            foreach (var path in paths)
                if (A2UiData.TryRead(model, Bind(Text(path)), out var value)) context[Text(path)] = value?.DeepClone();
        var input = new JsonObject
        {
            ["surfaceId"] = surfaceId, ["sourceComponentId"] = componentId,
            ["actionName"] = Text(action["name"]), ["context"] = context,
        };
        if (patches.Count > 0) input["dataPatches"] = patches.DeepClone();
        return input;
    }
}
