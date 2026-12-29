using Misi.Native.Core.Experience;
using Misi.Native.Core.Parity;
using System.Net.Http.Json;
using System.Text.Json;

namespace Misi.Native.Core.Protocol;

public sealed record OfficePdf(byte[] Data, string Version, string[] MissingFonts);
public sealed record OfficeRegion(int X, int Y, int Width, int Height, int PixelWidth, int PixelHeight)
{
    public object Area => new { X, Y, Width, Height };
    internal object Pixels => new { X, Y, Width, Height, PixelWidth, PixelHeight };
}

public sealed partial class DshRpcClient
{
    /// <summary>Accept a complete conversion only while source identity and renderer generation still match.</summary>
    public async Task<OfficePdf> OfficePdfAsync(string workspaceFileScopeId, string path, CancellationToken ct)
    {
        var (value, data) = await OfficeAttachment(RemoteEndpoint.OfficeKit.Render.RequireMode(ParityMethodMode.Unary),
            new { workspaceFileScopeId, path, priority = "foreground" }, "data", 100 * 1024 * 1024, ct);
        if (value.GetProperty("offset").GetInt64() != 0 || !value.GetProperty("eof").GetBoolean()
            || value.GetProperty("bytes").GetInt64() != data.Length || !data.AsSpan().StartsWith("%PDF-"u8))
            throw InvalidBytes();
        var version = value.GetProperty("version").GetString();
        var current = await CallRawAsync(RemoteEndpoint.WorkspaceFiles.Stat, new { workspaceFileScopeId, path }, ct);
        var generation = await CallRawAsync(RemoteEndpoint.OfficeKit.Generation, new { }, ct);
        if (string.IsNullOrEmpty(version) || current.GetProperty("version").GetString() != version
            || current.GetProperty("absolutePath").GetString() != value.GetProperty("absolutePath").GetString()
            || generation.GetString() != value.GetProperty("generation").GetString())
            throw new RemoteError("workspace-file/changed", "Office source or renderer changed.");
        return new(data, version, value.GetProperty("missingFonts").Deserialize<string[]>() ?? []);
    }

    /// <summary>Return premultiplied BGRA pixels for the requested WinUI bitmap.</summary>
    public async Task<byte[]> OfficePixelsAsync(string documentId, OfficeRegion region, long maxBytes, CancellationToken ct,
        int? part = null)
    {
        if (region.PixelWidth is < 1 or > 4096 || region.PixelHeight is < 1 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(region));
        var length = region.PixelWidth * region.PixelHeight * 4;
        if (length > maxBytes) throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativePreviewExceedsSizeLimit]);
        object request = part.HasValue
            ? new { region.X, region.Y, region.Width, region.Height, region.PixelWidth, region.PixelHeight, part }
            : region.Pixels;
        var (value, pixels) = await OfficeAttachment(RemoteEndpoint.OfficePreview.PagePreview.RequireMode(ParityMethodMode.Unary),
            new { documentId, request }, "rgba", length, ct).ConfigureAwait(false);
        if (value.GetProperty("documentId").GetString() != documentId || value.TryGetProperty("failed", out _)
            || value.GetProperty("width").GetInt32() != region.PixelWidth
            || value.GetProperty("height").GetInt32() != region.PixelHeight || pixels.Length != length)
            throw InvalidBytes();
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var alpha = pixels[i + 3];
            var red = pixels[i];
            pixels[i] = (byte)((pixels[i + 2] * alpha + 127) / 255);
            pixels[i + 1] = (byte)((pixels[i + 1] * alpha + 127) / 255);
            pixels[i + 2] = (byte)((red * alpha + 127) / 255);
        }
        return pixels;
    }

    private async Task<(JsonElement, byte[])> OfficeAttachment(string method, object args, string field,
        int limit, CancellationToken ct)
    {
        var rpcId = Guid.NewGuid().ToString("N");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, "api/" + method))
        {
            Content = JsonContent.Create(new { type = "client-request", rpcId, method, payload = new { args } })
        };
        request.Headers.TryAddWithoutValidation("Cookie", _cookieHeader);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new RemoteError($"http/{(int)response.StatusCode}", "Office transfer failed.");
        await response.Content.LoadIntoBufferAsync(limit + 1048576).WaitAsync(ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var media = response.Content.Headers.ContentType;
        if (media?.MediaType == "application/json")
        {
            using var error = JsonDocument.Parse(body);
            var root = error.RootElement;
            var failure = root.GetProperty("result");
            if (root.GetProperty("rpcId").GetString() == rpcId && !failure.GetProperty("ok").GetBoolean())
                throw RemoteError.FromJson(failure.GetProperty("error"));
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
            || segments.GetArrayLength() != 1 || segments[0].GetString() != field
            || value.GetProperty(field).ValueKind != JsonValueKind.Null || data.Length > limit)
            throw InvalidBytes();
        return (value.Clone(), data.ToArray());
    }
}
