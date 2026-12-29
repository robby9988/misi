using Misi.Native.Core.Experience;
using Misi.Native.Core.Parity;
using System.Text.Json;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.DynamicNative;

/// <summary>One native surface per authorized activation. Remove must also detach the button handlers.</summary>
public interface IDynamicSurface
{
    Task<bool> Approve(DynamicClient client, string method, JsonElement args);
    void BeginRender(DynamicClient client);
    void Show(DynamicClient client, string slot, DynamicNode? root);
    void Remove();
}

internal sealed class InvocationFailure(string message) : Exception(message);

/// <summary>Run-scoped authority for the interpreter. Rendering begins only after the Host accepts activation.</summary>
public sealed class DynamicClient : IDisposable
{
    private readonly DshRpcClient rpc;
    private readonly IDynamicSurface view;
    private readonly ClientProgram program;
    private readonly CancellationTokenSource lifetime;
    private bool busy;
    public string AgentId { get; }
    public string PluginId { get; }
    public DynamicRun Run { get; }
    public CancellationToken Token { get; }
    internal bool Loading { get; private set; } = true;
    public bool Removed { get; private set; }

    internal DynamicClient(DshRpcClient rpc, DynamicPlugin row, DynamicRun run, IDynamicSurface view, CancellationToken ct)
    {
        this.rpc = rpc;
        this.view = view;
        AgentId = row.AgentId;
        PluginId = row.PluginId;
        Run = run;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Token = lifetime.Token;
        program = new ClientProgram(this);
    }

    internal async Task Load(string code)
    {
        await program.Load(code);
        Token.ThrowIfCancellationRequested();
        Loading = false;
    }

    internal async Task<JsonElement> Invoke(string method, JsonElement args)
    {
        if (!await view.Approve(this, method, args)) throw new InvocationFailure(AppStrings.Current[AppStringKeys.NativeHostCallCanceled]);
        Token.ThrowIfCancellationRequested();
        JsonElement result;
        try
        {
            result = await rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.Invoke,
                new { PluginId, Run.PluginRunId, method, args }, Token);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw new InvocationFailure(AppStrings.Current[AppStringKeys.NativeHostResultUnconfirmedRefreshStatus]);
        }
        Token.ThrowIfCancellationRequested();
        if (result.GetProperty("ok").GetBoolean() && result.TryGetProperty("value", out var value)) return value;
        throw new InvocationFailure(AppStrings.Current[AppStringKeys.NativeHostCallFailedCheckRunAndMethod]);
    }

    /// <summary>Button tokens expire at every render. A stale control cannot invoke a new activation.</summary>
    public async Task<string?> Display(int? action = null)
    {
        if (busy || Removed || Loading) return null;
        busy = true;
        var rendering = action == null;
        try
        {
            Token.ThrowIfCancellationRequested();
            if (action is int id && !await program.Click(id)) return null;
            rendering = true;
            Token.ThrowIfCancellationRequested();
            view.BeginRender(this);
            for (var i = 0; i < program.SlotCount; i++)
            {
                var node = await program.Render(i);
                Token.ThrowIfCancellationRequested();
                var count = 0;
                CheckTree(node, 0, ref count);
                view.Show(this, program.CurrentSlot, node);
            }
            return null;
        }
        catch (OperationCanceledException) when (Token.IsCancellationRequested)
        {
            Dispose();
            return null;
        }
        catch (InvocationFailure failure)
        {
            Dispose();
            return failure.Message;
        }
        catch (Exception error)
        {
            var guard = error as ClientGuard;
            var slot = program.CurrentSlot;
            Dispose();
            if (guard == null && (!rendering || slot.Length == 0)) return AppStrings.Current[AppStringKeys.NativeClientOperationFailedLocalControlsRemoved];
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                if (guard != null)
                {
                    await rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.ReportClientGuardFailure,
                        new { AgentId, PluginId, Run.PluginRunId, failure = new { guard.Message } }, timeout.Token);
                    return AppStrings.Current[AppStringKeys.NativeUnauthorizedOperationBlockedLocalControlsRemoved];
                }
                await rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.ReportRenderFailure, new
                {
                    AgentId, PluginId, Run.PluginRunId,
                    failure = new { slot, message = AppStrings.Current[AppStringKeys.NativeUnsupportedNativeSlot], abdicated = true }
                }, timeout.Token);
                return AppStrings.Current[AppStringKeys.NativeSlotRenderingFailedLocalControlsRemoved];
            }
            catch (Exception)
            {
                return AppStrings.Current[AppStringKeys.NativeLocalControlsRemovedRefreshToVerifyThe];
            }
        }
        finally { busy = false; }
    }

    private static void CheckTree(DynamicNode? node, int depth, ref int count)
    {
        if (node == null) return;
        if (depth > 16 || ++count > 128) throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeTooManyNativeControlsOrNestingLevels]);
        foreach (var child in node.Children) CheckTree(child, depth + 1, ref count);
    }

    public void Dispose()
    {
        if (Removed) return;
        Removed = true;
        lifetime.Cancel();
        lifetime.Dispose();
        view.Remove();
    }
}
