using System.Net.Http.Headers;
using System.Text.Json;

namespace Misi.Native.Core.Protocol;

public sealed partial class DshRpcClient
{
    public async Task<JsonElement> ImportArchiveAsync(string workspaceId, Stream archive, long maxBytes,
        IProgress<(int Done, int Total)> progress, CancellationToken ct)
    {
        if (!archive.CanSeek || archive.Length <= 0 || archive.Length > maxBytes)
            throw new InvalidDataException("Archive exceeds the import limit or is empty");
        archive.Position = 0;
        var route = "api/deepseek-chat-import/archive?workspaceId=" + Uri.EscapeDataString(workspaceId);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, route));
        request.Content = new StreamContent(archive);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.TryAddWithoutValidation("Cookie", _cookieHeader);
        request.Headers.TryAddWithoutValidation("Origin", Origin);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            using var document = JsonDocument.Parse(line);
            var row = document.RootElement;
            if (row.GetProperty("type").GetString() == "progress")
            {
                progress.Report((row.GetProperty("done").GetInt32(), row.GetProperty("total").GetInt32()));
                continue;
            }
            if (!row.GetProperty("type").ValueEquals("outcome"))
                throw new InvalidDataException("Unexpected import response");
            var outcome = row.GetProperty("outcome");
            if (outcome.GetProperty("ok").GetBoolean() &&
                outcome.GetProperty("value").GetProperty("workspaceId").GetString() != workspaceId)
                throw new InvalidDataException("Unexpected destination");
            return outcome.Clone();
        }
        throw new EndOfStreamException("Import ended before the result arrived");
    }
}
