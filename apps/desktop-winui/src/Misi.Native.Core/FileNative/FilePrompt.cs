using Misi.Native.Core.Experience;
using Misi.Native.Core.Parity;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Misi.Native.Core.Protocol;

public sealed partial class DshRpcClient
{
    // Larger files use the Host streaming route to avoid holding multiple base64 copies.
    private const int InlineUploadBytes = 512 * 1024;

    private async Task<JsonElement> StreamPromptFileAsync(string sessionId, string name, Stream file, CancellationToken ct)
    {
        var query = $"sessionId={Uri.EscapeDataString(sessionId)}&name={Uri.EscapeDataString(name)}";
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri, $"api/session/uploadFileBinary?{query}"))
        {
            Content = new StreamContent(file),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.TryAddWithoutValidation("Cookie", _cookieHeader);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var result = document.RootElement;
        if (!result.GetProperty("ok").GetBoolean()) throw RemoteError.FromJson(result.GetProperty("error"));
        return result.GetProperty("value").Clone();
    }

    private async Task<string> StagePromptFileAsync(string sessionId, string path, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        var name = Path.GetFileName(path);
        var length = file.Length;
        JsonElement value;
        if (length <= InlineUploadBytes)
        {
            var data = new byte[(int)length];
            await file.ReadExactlyAsync(data, ct).ConfigureAwait(false);
            value = await CallRawAsync(RemoteEndpoint.FileUploads.Upload, new { agentId = sessionId, request = new { name, data } }, ct)
                .ConfigureAwait(false);
        }
        else value = await StreamPromptFileAsync(sessionId, name, file, ct).ConfigureAwait(false);

        var receipt = value.GetProperty("receiptId").GetString();
        var stored = value.GetProperty("file");
        if (string.IsNullOrWhiteSpace(receipt) || string.IsNullOrWhiteSpace(stored.GetProperty("attachmentId").GetString())
            || string.IsNullOrWhiteSpace(stored.GetProperty("name").GetString()) || stored.GetProperty("bytes").GetInt64() != length)
            throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeUploadReceiptMismatch]);
        return receipt;
    }

    /// <summary>Submit only after every staged receipt has been checked in the destination session.</summary>
    public async Task SendFilePromptAsync(string sessionId, string requestId, string text, IReadOnlyList<string> paths,
        CancellationToken ct)
    {
        if (paths.Count == 0) throw new ArgumentException(nameof(paths));
        var content = new List<object>();
        if (text.Length > 0) content.Add(new { type = "text", text });
        foreach (var path in paths)
        {
            var receiptId = await StagePromptFileAsync(sessionId, path, ct).ConfigureAwait(false);
            content.Add(new { type = "file", receiptId });
        }
        var request = new { sessionId, requestId, mode = "queue", content };
        var result = await CallRawAsync(RemoteEndpoint.Session.Prompt, new { request }, ct).ConfigureAwait(false);
        if (!result.GetProperty("accepted").GetBoolean()) throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeMessageReceiptUnconfirmed]);
    }
}
