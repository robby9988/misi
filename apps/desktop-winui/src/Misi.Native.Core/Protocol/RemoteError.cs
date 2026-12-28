using System.Text.Json;

namespace Misi.Native.Core.Protocol;

/// <summary>
/// Structured error returned by the Desktop Host Gateway or Connection RPC layer.
/// </summary>
public sealed class RemoteError : Exception
{
    public string Code { get; }
    public string? DetailsJson { get; }

    public RemoteError(string code, string message, string? detailsJson = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        DetailsJson = detailsJson;
    }

    public static RemoteError FromJson(JsonElement errorElement)
    {
        var code = errorElement.TryGetProperty("code", out var c) ? c.GetString() ?? "gateway/internal" : "gateway/internal";
        var message = errorElement.TryGetProperty("message", out var m) ? m.GetString() ?? code : code;
        var details = errorElement.TryGetProperty("details", out var d) ? d.GetRawText() : null;
        return new RemoteError(code, message, details);
    }
}
