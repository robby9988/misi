using System.Buffers;
using System.Net.Http.Headers;
using System.Text.Json;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Host;

namespace Misi.Native.Core.Protocol;

/// <summary>
/// Unary HTTP JSON-RPC client speaking the exact Connection /api/&lt;endpoint&gt; protocol
/// authenticated with Cookie: dsh-desktop-session=&lt;secret&gt;.
/// </summary>
public sealed partial class DshRpcClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Uri _baseUri;
    internal string Origin => _baseUri.GetLeftPart(UriPartial.Authority);
    private readonly string _cookieHeader;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly MediaTypeHeaderValue JsonMediaType = new("application/json") { CharSet = "utf-8" };

    public DshRpcClient(Uri baseUri, string desktopSecret, HttpClient? httpClient = null)
    {
        _baseUri = HostAttachSecurity.ValidateUri(baseUri);
        _cookieHeader = $"{HostSecret.CookieName}={desktopSecret}";
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        });
    }

    internal static byte[] SerializeRpcRequestUtf8(string rpcId, string method, object? args)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type"u8, "client-request"u8);
            writer.WriteString("rpcId"u8, rpcId);
            writer.WriteString("method"u8, method);
            writer.WritePropertyName("payload"u8);
            writer.WriteStartObject();
            writer.WritePropertyName("args"u8);
            WriteArgs(writer, args);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteArgs(Utf8JsonWriter writer, object? args)
    {
        if (args is null)
        {
            writer.WriteStartObject();
            writer.WriteEndObject();
            return;
        }
        if (args is JsonElement element)
        {
            element.WriteTo(writer);
            return;
        }
        JsonSerializer.Serialize(writer, args, args.GetType(), JsonOptions);
    }

    private static ByteArrayContent CreateJsonUtf8Content(byte[] utf8Bytes)
    {
        var content = new ByteArrayContent(utf8Bytes);
        content.Headers.ContentType = JsonMediaType;
        return content;
    }

    public async Task<JsonElement> CallRawAsync(RemoteEndpoint target, object? args, CancellationToken ct = default)
    {
        var endpoint = target.RequireMode(ParityMethodMode.Unary);
        var rpcId = Guid.NewGuid().ToString("N");
        var requestUri = HostAttachSecurity.ValidateRequestUri(_baseUri, new Uri(_baseUri, $"api/{endpoint}"));
        var utf8Body = SerializeRpcRequestUtf8(rpcId, endpoint, args);

        using var request = new HttpRequestMessage(HttpMethod.Post, requestUri)
        {
            Content = CreateJsonUtf8Content(utf8Body),
        };
        request.Headers.TryAddWithoutValidation("Cookie", _cookieHeader);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new RemoteError(
                $"http/{(int)response.StatusCode}",
                $"RPC {endpoint} failed with HTTP {(int)response.StatusCode}.");
        }

        await using var responseStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(responseStream, cancellationToken: ct).ConfigureAwait(false);
        var root = doc.RootElement;
        if (!root.TryGetProperty("result", out var resultElement))
        {
            throw new RemoteError("gateway/protocol", $"RPC {endpoint} returned envelope without result.");
        }

        var ok = resultElement.TryGetProperty("ok", out var okProp) && okProp.GetBoolean();
        if (!ok)
        {
            if (resultElement.TryGetProperty("error", out var errorProp))
            {
                throw RemoteError.FromJson(errorProp);
            }
            throw new RemoteError("gateway/internal", $"RPC {endpoint} failed without structured error.");
        }

        return resultElement.TryGetProperty("value", out var valueProp)
            ? valueProp.Clone()
            : default;
    }

    public async Task<T?> CallAsync<T>(RemoteEndpoint endpoint, object? args, CancellationToken ct = default)
    {
        var raw = await CallRawAsync(endpoint, args, ct).ConfigureAwait(false);
        if (raw.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return default;
        }
        return raw.Deserialize<T>(JsonOptions);
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
