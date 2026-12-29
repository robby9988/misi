using System.Text.Json.Nodes;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.Rendering;

public enum A2UiDelivery { ResolvedWait, Steered, NotFound, Closed }

public static class A2UiActions
{
    /// <summary>Submit only the declared event and edited data to the originating live agent.</summary>
    public static async Task<A2UiDelivery> SendAsync(DshRpcClient rpc, string sessionId, JsonObject input, CancellationToken token)
    {
        var result = await rpc.CallRawAsync(RemoteEndpoint.A2ui.DispatchAction, new { agentId = sessionId, input }, token);
        if (result.GetProperty("accepted").GetBoolean())
            return result.GetProperty("delivery").GetString() == "resolved_wait" ? A2UiDelivery.ResolvedWait : A2UiDelivery.Steered;
        return result.GetProperty("reason").GetString() switch
        {
            "closed" => A2UiDelivery.Closed,
            "not_found" => A2UiDelivery.NotFound,
            _ => throw new InvalidDataException("无法识别操作结果"),
        };
    }
}
