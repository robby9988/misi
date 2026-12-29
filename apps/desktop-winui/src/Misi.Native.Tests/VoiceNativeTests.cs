using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.VoiceNative;
using Xunit;

namespace Misi.Native.Tests;

public sealed class VoiceNativeTests
{
    [Fact]
    public void WindowsExtraChunksAreRemovedBeforeTranscription()
    {
        byte[] pcm = [1, 2, 3, 4];
        var canonical = VoiceWave.Wrap(pcm, 16000);
        Assert.Equal(48, canonical.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(canonical, 0, 4));
        Assert.Equal(32000, BinaryPrimitives.ReadInt32LittleEndian(canonical.AsSpan(28)));
        Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(canonical.AsSpan(40)));
        byte[] recorded = [.. canonical[..36], .. "JUNK"u8, 1, 0, 0, 0, 7, 0, .. canonical[36..]];
        BinaryPrimitives.WriteInt32LittleEndian(recorded.AsSpan(4), recorded.Length - 8);
        Assert.Equal(canonical, VoiceWave.Recording(recorded, 2));
        Assert.Throws<InvalidDataException>(() => VoiceWave.Recording(recorded, 1));
        Assert.Equal(VoiceWave.Wrap([1, 2], 16000), VoiceWave.Recording(recorded, 1, stoppedAtLimit: true));
        Assert.Throws<InvalidDataException>(() => VoiceWave.Recording(recorded[..^1], 2));
        Assert.Throws<InvalidDataException>(() => VoiceWave.Recording(VoiceWave.Wrap(pcm, 24000), 2));
        Assert.Throws<InvalidDataException>(() => VoiceWave.Wrap([1], 16000));
        Assert.Equal(16000, VoiceWave.SampleLimit(40000, 1));
        Assert.Equal(2, VoiceWave.SampleLimit(49, 30));
    }

    private sealed class Transport : HttpMessageHandler
    {
        public List<JsonElement> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            Requests.Add(body.GetProperty("payload").GetProperty("args"));
            object? value = body.GetProperty("method").GetString() switch
            {
                "speech/configure" or "speech/prepare" or "speech/cancelPreparation" => null,
                "speech/catalog" => new { providers = Array.Empty<object>(), selection = new { mode = "auto", providerId = "local", language = "zh" } },
                "speech/transcribe" => new { text = "草稿" },
                "readAloud/plan" => new { seq = 42, segments = new[] { new { start = 0, end = 3 } }, voice = "a", sampleRate = 24000 },
                _ => throw new InvalidOperationException()
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { result = new { ok = true, value } }))
            };
        }
    }

    [Fact]
    public async Task SelectionReadbackDistinguishesAutomaticFromExplicitAndUsesHostArguments()
    {
        var handler = new Transport();
        var uri = new Uri("http://localhost/");
        using var http = new HttpClient(handler);
        using var rpc = new DshRpcClient(uri, "", http);
        await using var mux = new RemoteMuxClient(uri, "");
        var client = new VoiceClient(rpc, mux);
        var ct = CancellationToken.None;
        await client.SaveSpeech("auto", "zh", ct);
        Assert.Equal("auto", handler.Requests[0].GetProperty("patch").GetProperty("providerId").GetString());
        await Assert.ThrowsAsync<InvalidDataException>(() => client.SaveSpeech("local", "zh", ct));
        await client.Prepare("local", "mirror", ct);
        Assert.Equal("mirror", handler.Requests[4].GetProperty("options").GetProperty("downloadSource").GetString());
        await client.CancelPreparation("local", ct);
        Assert.Equal("local", handler.Requests[6].GetProperty("providerId").GetString());
        var wave = VoiceWave.Wrap([1, 2], 16000);
        Assert.Equal("草稿", await client.Transcribe("local", "zh", wave, ct));
        Assert.Equal(wave, handler.Requests[8].GetProperty("request").GetProperty("audioBase64").GetBytesFromBase64());
        var plan = await client.Plan(new ReadingTarget("s", "m"), ct);
        Assert.Equal("m", handler.Requests[9].GetProperty("target").GetProperty("messageId").GetString());
        Assert.Equal(42, plan.Seq);
        Assert.Equal(3, Assert.Single(plan.Segments).End);
    }
}
