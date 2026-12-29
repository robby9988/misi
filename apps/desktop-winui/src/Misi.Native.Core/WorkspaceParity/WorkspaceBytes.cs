using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Misi.Native.Core.Host;
using Misi.Native.Core.Parity;

namespace Misi.Native.Core.Protocol;

public sealed partial class DshRpcClient
{
    /// <summary>Read a complete preview through Connection, checking the Host identity again after transfer.</summary>
    public async Task<byte[]> ReadWorkspaceBytesAsync(string workspaceFileScopeId, string path, CancellationToken ct)
    {
        var method = RemoteEndpoint.WorkspaceFiles.ReadBytes.RequireMode(ParityMethodMode.Unary);
        const int maxBytes = 32 * 1024 * 1024;
        var rpcId = Guid.NewGuid().ToString("N");
        var args = new { workspaceFileScopeId, path, options = new { } };
        using var request = new HttpRequestMessage(HttpMethod.Post, HostAttachSecurity.ValidateRequestUri(_baseUri, new Uri(_baseUri, "api/" + method)))
        {
            Content = JsonContent.Create(new { type = "client-request", rpcId, method, payload = new { args } })
        };
        request.Headers.TryAddWithoutValidation("Cookie", _cookieHeader);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new RemoteError($"http/{(int)response.StatusCode}", "Workspace byte read failed.");
        await response.Content.LoadIntoBufferAsync(maxBytes + 65536).WaitAsync(ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var media = response.Content.Headers.ContentType;
        if (media?.MediaType == "application/json")
        {
            using var error = JsonDocument.Parse(body);
            var root = error.RootElement;
            if (root.GetProperty("rpcId").GetString() == rpcId && !root.GetProperty("result").GetProperty("ok").GetBoolean())
                throw RemoteError.FromJson(root.GetProperty("result").GetProperty("error"));
            throw InvalidBytes();
        }
        var boundary = media?.Parameters.FirstOrDefault(p => p.Name == "boundary")?.Value?.Trim('"');
        if (media?.MediaType != "multipart/form-data" || string.IsNullOrEmpty(boundary) || boundary.Length > 70)
            throw InvalidBytes();
        var parts = ReadParts(body, boundary);
        using var metadata = JsonDocument.Parse(parts["metadata"]);
        var envelope = metadata.RootElement;
        var result = envelope.GetProperty("result");
        var attachments = envelope.GetProperty("attachments");
        if (envelope.GetProperty("type").GetString() != "server-response" || envelope.GetProperty("rpcId").GetString() != rpcId
            || !result.GetProperty("ok").GetBoolean() || attachments.GetArrayLength() != 1)
            throw InvalidBytes();
        var attachment = attachments[0];
        var segments = attachment.GetProperty("path");
        var value = result.GetProperty("value");
        var data = parts["bytes-0"];
        if (attachment.GetProperty("codec").GetString() != "bytes" || attachment.GetProperty("part").GetString() != "bytes-0"
            || segments.GetArrayLength() != 1 || segments[0].GetString() != "data"
            || value.GetProperty("data").ValueKind != JsonValueKind.Null || value.GetProperty("offset").GetInt64() != 0
            || !value.GetProperty("eof").GetBoolean() || data.Length > maxBytes
            || value.TryGetProperty("bytes", out var size) && size.GetInt64() != data.Length)
            throw InvalidBytes();
        var version = value.GetProperty("version").GetString();
        var absolute = value.GetProperty("absolutePath").GetString();
        if (string.IsNullOrEmpty(version) || string.IsNullOrEmpty(absolute)) throw InvalidBytes();
        var current = await CallRawAsync(RemoteEndpoint.WorkspaceFiles.Stat, new { workspaceFileScopeId, path }, ct).ConfigureAwait(false);
        if (current.GetProperty("version").GetString() != version || current.GetProperty("absolutePath").GetString() != absolute)
            throw new RemoteError("workspace-file/changed", "Workspace file changed during preview.");
        return data.ToArray();
    }

    private static RemoteError InvalidBytes() => new("gateway/protocol", "Invalid workspace file response.");

    private static Dictionary<string, ReadOnlyMemory<byte>> ReadParts(byte[] body, string boundary)
    {
        var parts = new Dictionary<string, ReadOnlyMemory<byte>>();
        var delimiter = Encoding.ASCII.GetBytes("\r\n--" + boundary);
        var rest = body.AsSpan();
        if (!rest.StartsWith(delimiter.AsSpan(2))) throw InvalidBytes();
        rest = rest[(delimiter.Length - 2)..];
        while (rest.StartsWith("\r\n"u8))
        {
            rest = rest[2..];
            var end = rest.IndexOf("\r\n\r\n"u8);
            if (end is < 0 or > 8192) throw InvalidBytes();
            var headers = Encoding.ASCII.GetString(rest[..end]).Split("\r\n");
            var header = headers.FirstOrDefault(h => h.StartsWith("Content-Disposition:", StringComparison.OrdinalIgnoreCase));
            if (header == null || !ContentDispositionHeaderValue.TryParse(header[20..].Trim(), out var disposition))
                throw InvalidBytes();
            var name = disposition.Name?.Trim('"');
            if (name is not ("metadata" or "bytes-0")) throw InvalidBytes();
            rest = rest[(end + 4)..];
            var length = rest.IndexOf(delimiter);
            if (length < 0 || !parts.TryAdd(name, body.AsMemory(body.Length - rest.Length, length))) throw InvalidBytes();
            rest = rest[(length + delimiter.Length)..];
        }
        if (parts.Count != 2 || !(rest.SequenceEqual("--"u8) || rest.SequenceEqual("--\r\n"u8))) throw InvalidBytes();
        return parts;
    }
}
