using Misi.Native.Core.Experience;
using System.Globalization;
using System.Text.Json;
using static Misi.Native.Core.DynamicNative.ClientSyntax;
using Fields = System.Collections.Generic.Dictionary<string, object?>;

namespace Misi.Native.Core.DynamicNative;

/// <summary>Only validated text, containers and button actions reach the native control factory.</summary>
public sealed record DynamicNode(string Tag, string Text, int? Action, bool Disabled, DynamicNode[] Children);

internal sealed class ComponentFailure : Exception;

/// <summary>One isolated activation. Objects are own-property maps, closures and capability tokens stay local.</summary>
internal sealed class ClientProgram(DynamicClient client)
{
    private enum Capability { HostCall, Register, Inject, Element, State, String, Error }
    private sealed record Closure(Lambda Function, Scope Capture);
    private sealed class Scope(Scope? parent)
    {
        private readonly Scope? Parent = parent;
        internal readonly Fields Values = new();
        internal object? Read(string name)
        {
            for (var scope = this; scope != null; scope = scope.Parent)
                if (scope.Values.TryGetValue(name, out var value)) return value;
            throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeUnauthorizedClientName]);
        }
    }

    private sealed class Slot(string name, Closure component)
    {
        internal readonly string Name = name;
        internal readonly Closure Component = component;
        internal readonly List<object?> State = [];
    }

    private sealed record Setter(Slot Owner, int Index);
    private readonly List<Slot> slots = [];
    private readonly Dictionary<int, (Slot Owner, Closure Handler)> actions = [];
    private int nextAction;
    private int remaining;
    private int textBudget;
    private int calls;
    private int hook;
    private Slot? rendering;
    internal string CurrentSlot { get; private set; } = "";
    internal int SlotCount => slots.Count;

    private void Begin()
    {
        remaining = 4096;
        textBudget = 65536;
        calls = 0;
    }

    private void Step(int depth)
    {
        client.Token.ThrowIfCancellationRequested();
        if (depth > 48 || --remaining < 0) throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeClientExecutionLimitExceeded]);
    }

    private string Count(string text)
    {
        textBudget -= text.Length;
        if (textBudget < 0) throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeClientTextTooLong]);
        return text;
    }

    internal async Task Load(string source)
    {
        Begin();
        var root = new Scope(null);
        root.Values.Add("host", new Fields { ["call"] = Capability.HostCall });
        root.Values.Add("React", new Fields { ["createElement"] = Capability.Element, ["useState"] = Capability.State });
        root.Values.Add("String", Capability.String);
        root.Values.Add("Error", Capability.Error);
        var plugin = await Execute(new ClientSyntax(source).Parse(), root, 0);
        var context = new Fields();
        if (plugin is Fields fields)
        {
            if (fields.TryGetValue("inject", out var services))
            {
                if (services is not object?[] inject || inject.Any(x => x is not "slots"))
                    throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeOnlyTheSlotsServiceIsAvailable]);
                if (inject.Length > 0)
                    context.Add("slots", new Fields { ["inject"] = Capability.Inject, ["register"] = Capability.Register });
            }
            plugin = fields.GetValueOrDefault("apply");
        }
        if (plugin is not Closure apply) throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeMissingClientApplyFunction]);
        await Run(apply, [context], 0);
    }

    internal async Task<DynamicNode?> Render(int index)
    {
        if (index == 0)
        {
            Begin();
            actions.Clear();
        }
        rendering = slots[index];
        CurrentSlot = rendering.Name;
        hook = 0;
        try
        {
            var value = await Run(rendering.Component, [new Fields()], 0);
            return value == null ? null : Node(value);
        }
        finally { rendering = null; }
    }

    internal async Task<bool> Click(int id)
    {
        if (!actions.TryGetValue(id, out var action)) return false;
        Begin();
        CurrentSlot = action.Owner.Name;
        await Run(action.Handler, [], 0);
        return true;
    }

    private async Task<object?> Execute(Statement[] statements, Scope scope, int depth)
    {
        foreach (var statement in statements)
        {
            Step(depth);
            var result = await Evaluate(statement.Value, scope, depth + 1);
            switch (statement.Kind)
            {
                case "return": return result;
                case "throw": throw new ComponentFailure();
                case "const": scope.Values.Add(statement.Names[0], result); break;
                case "unpack":
                    if (result is not object?[] values || values.Length < statement.Names.Length) throw new ClientGuard();
                    for (var i = 0; i < statement.Names.Length; i++) scope.Values.Add(statement.Names[i], values[i]);
                    break;
            }
        }
        return null;
    }

    private async Task<object?> Run(Closure closure, object?[] args, int depth)
    {
        Step(depth);
        var scope = new Scope(closure.Capture);
        var parameters = closure.Function.Parameters;
        for (var i = 0; i < parameters.Length; i++) scope.Values.Add(parameters[i], args.ElementAtOrDefault(i));
        return await Execute(closure.Function.Body, scope, depth + 1);
    }

    private async Task<object?[]> Values(Expression[] expressions, Scope scope, int depth)
    {
        var values = new object?[expressions.Length];
        for (var i = 0; i < expressions.Length; i++) values[i] = await Evaluate(expressions[i], scope, depth);
        return values;
    }

    private async Task<object?> Evaluate(Expression expression, Scope scope, int depth)
    {
        Step(depth);
        switch (expression)
        {
            case Literal literal: return literal.Value;
            case Reference reference: return scope.Read(reference.Name);
            case Lambda function: return new Closure(function, scope);
            case ArrayLiteral array: return await Values(array.Elements, scope, depth + 1);
            case ObjectLiteral obj:
                var fields = new Fields();
                foreach (var (key, value) in obj.Fields) fields.Add(key, await Evaluate(value, scope, depth + 1));
                return fields;
            case Member member:
                var target = await Evaluate(member.Target, scope, depth + 1);
                if (target is Fields map && map.TryGetValue(member.Key, out var property)) return property;
                throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeUnauthorizedClientMember]);
            case Add add:
                var left = await Evaluate(add.Left, scope, depth + 1);
                var right = await Evaluate(add.Right, scope, depth + 1);
                if (left is double a && right is double b && double.IsFinite(a + b)) return a + b;
                return Count(Text(left) + Text(right));
            case Call call:
                var callable = await Evaluate(call.Target, scope, depth + 1);
                var args = await Values(call.Args, scope, depth + 1);
                return await Invoke(callable, args, depth + 1);
            default: throw new ClientGuard();
        }
    }

    private async Task<object?> Invoke(object? target, object?[] args, int depth)
    {
        Step(depth);
        switch (target)
        {
            case Closure closure: return await Run(closure, args, depth + 1);
            case Capability.String when args.Length == 1: return Text(args[0]);
            case Capability.Error: return null;
            case Capability.Register when client.Loading && args is [Fields options, Closure component]:
                if (options.GetValueOrDefault("name") is not string { Length: > 0 and <= 160 } name || slots.Count >= 16)
                    throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeSlotNameOrCountExceedsLimit]);
                slots.Add(new Slot(name, component));
                return null;
            case Capability.Inject when client.Loading && args is [string slotName, Closure factory]:
                var before = slots.Count;
                await Run(factory, [], depth + 1);
                if (slots.Skip(before).Any(slot => slot.Name != slotName)) throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeSlotNameMismatch]);
                return null;
            case Capability.Element when rendering != null: return Element(args, rendering);
            case Capability.State when rendering != null && args.Length == 1:
                if (hook >= 32) throw new ClientGuard();
                if (hook == rendering.State.Count) rendering.State.Add(args[0]);
                return new object?[] { rendering.State[hook], new Setter(rendering, hook++) };
            case Setter setter when rendering == null && !client.Loading && args.Length == 1:
                var value = args[0] is Closure update
                    ? await Run(update, [setter.Owner.State[setter.Index]], depth + 1) : args[0];
                ValidateData(value, 0);
                setter.Owner.State[setter.Index] = value;
                return null;
            case Capability.HostCall when rendering == null && args is [string method, ..] && args.Length <= 2:
                if (++calls > 8 || string.IsNullOrWhiteSpace(method) || method.Length > 128 || method.Any(char.IsControl))
                    throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeHostCallLimitExceeded]);
                var data = args.ElementAtOrDefault(1);
                ValidateData(data, 0);
                var json = JsonSerializer.SerializeToElement(data);
                if (json.GetRawText().Length > 16384) throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeHostArgumentsTooLarge]);
                return ReadData(await client.Invoke(method, json), 0);
            default: throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeUnauthorizedClientCapability]);
        }
    }

    // Count repeated references before serialization, including shared subtrees in otherwise tiny expressions.
    private void ValidateData(object? data, int depth)
    {
        Step(depth);
        if (depth > 16) throw new ClientGuard();
        switch (data)
        {
            case null or bool or double: return;
            case string text: Count(text); return;
            case object?[] items:
                foreach (var item in items) ValidateData(item, depth + 1);
                break;
            case Fields fields:
                foreach (var (key, value) in fields)
                {
                    Count(key);
                    ValidateData(value, depth + 1);
                }
                break;
            default: throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeHostAcceptsJsonArgumentsOnly]);
        }
    }

    private object? ReadData(JsonElement data, int depth)
    {
        Step(depth);
        if (depth > 16) throw new ClientGuard();
        return data.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => Count(data.GetString()!),
            JsonValueKind.Number when data.TryGetDouble(out var n) && double.IsFinite(n) => n,
            JsonValueKind.True or JsonValueKind.False => data.GetBoolean(),
            JsonValueKind.Array => data.EnumerateArray().Select(x => ReadData(x, depth + 1)).ToArray(),
            JsonValueKind.Object => data.EnumerateObject().ToDictionary(x => Count(x.Name), x => ReadData(x.Value, depth + 1)),
            _ => throw new ClientGuard()
        };
    }

    private static string Text(object? value) => value switch
    {
        null => "null", string text => text, bool flag => flag ? "true" : "false",
        double number => number.ToString("R", CultureInfo.InvariantCulture), _ => throw new ComponentFailure()
    };

    private DynamicNode Node(object value) =>
        value as DynamicNode ?? new("text", Count(Text(value)), null, false, []);

    private DynamicNode Element(object?[] args, Slot owner)
    {
        if (args is not [string tag, ..] || tag is not ("div" or "p" or "span" or "strong" or "button" or "section" or "h1" or "h2" or "h3"))
            throw new ComponentFailure();
        var props = args.ElementAtOrDefault(1) switch
        {
            null => new Fields(), Fields fields => fields, _ => throw new ComponentFailure()
        };
        int? action = null;
        if (props.TryGetValue("onClick", out var click))
        {
            if (tag != "button" || click is not Closure handler) throw new ComponentFailure();
            action = checked(++nextAction);
            actions.Add(action.Value, (owner, handler));
        }
        var children = args.Skip(2).OfType<object>().Where(x => x is not bool).Select(Node).ToArray();
        return new(tag, "", action, props.GetValueOrDefault("disabled") is true, children);
    }
}
