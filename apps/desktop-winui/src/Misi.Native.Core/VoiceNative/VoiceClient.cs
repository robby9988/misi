using Misi.Native.Core.Experience;
using Misi.Native.Core.Parity;
using System.Text.Json;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.VoiceNative;

public sealed record Preparation(string Phase, string? Reason, long CompletedBytes, long? TotalBytes);
public sealed record Recognizer(string Id, string Name, string Location, string[] Languages,
    string[]? DownloadSources, Preparation Preparation);
public sealed record SpeechChoice(string Mode, string ProviderId, string Language);
public sealed record SpeechCatalog(Recognizer[] Providers, SpeechChoice Selection, int MaxAudioBytes, double MaxDurationSeconds);
public sealed record VoiceFacts(string[] Voices, string Voice, int SampleRate);
public sealed record ReadingStatus(string State, VoiceFacts? Synthesis);
public sealed record ReadingSegment(int Start, int End);
public sealed record ReadingPlan(long Seq, ReadingSegment[] Segments, int SampleRate, string Voice);
public sealed record ReadingTarget(string SessionId, string MessageId);

/// <summary>Voice requests use the Host parameter names, including nested selection and request objects.</summary>
public sealed class VoiceClient(DshRpcClient rpc, RemoteMuxClient mux)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static T Decode<T>(JsonElement value) where T : class =>
        value.Deserialize<T>(Options) ?? throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeMissingSpeechServiceData]);

    public async Task<SpeechCatalog> Catalog(CancellationToken ct) =>
        Decode<SpeechCatalog>(await rpc.CallRawAsync(RemoteEndpoint.Speech.Catalog, new { }, ct));

    public Task<MuxStreamHandle> FollowSpeech(CancellationToken ct) =>
        mux.OpenStreamAsync(RemoteEndpoint.Speech.Follow, new { }, ct);

    public Task<MuxStreamHandle> FollowReading(CancellationToken ct) =>
        mux.OpenStreamAsync(RemoteEndpoint.ReadAloud.Follow, new { }, ct);

    public async Task<SpeechCatalog> SaveSpeech(string providerId, string language, CancellationToken ct)
    {
        await rpc.CallRawAsync(RemoteEndpoint.Speech.Configure, new { patch = new { providerId, language } }, ct);
        var saved = await Catalog(ct);
        var choice = saved.Selection;
        if (choice.Language != language || (providerId == "auto" ? choice.Mode != "auto" :
            choice.Mode != "explicit" || choice.ProviderId != providerId))
            throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeVoiceSettingsMismatchRefresh]);
        return saved;
    }

    public async Task<SpeechCatalog> Prepare(string providerId, string? source, CancellationToken ct)
    {
        object args = source == null ? new { providerId } : new { providerId, options = new { downloadSource = source } };
        await rpc.CallRawAsync(RemoteEndpoint.Speech.Prepare, args, ct);
        return await Catalog(ct);
    }

    public async Task<SpeechCatalog> CancelPreparation(string providerId, CancellationToken ct)
    {
        await rpc.CallRawAsync(RemoteEndpoint.Speech.CancelPreparation, new { providerId }, ct);
        return await Catalog(ct);
    }

    public async Task<string> Transcribe(string providerId, string language, byte[] wave, CancellationToken ct)
    {
        var result = await rpc.CallRawAsync(RemoteEndpoint.Speech.Transcribe, new
        {
            request = new { providerId, language, audioBase64 = Convert.ToBase64String(wave) }
        }, ct);
        var text = result.GetProperty("text").GetString();
        return string.IsNullOrWhiteSpace(text) ? throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeNoSpeechRecognizedRecordAgain]) : text;
    }

    public async Task<ReadingStatus> SaveVoice(string voice, CancellationToken ct)
    {
        await rpc.CallRawAsync(RemoteEndpoint.ReadAloud.Configure, new { selection = new { voice } }, ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        await using var stream = await FollowReading(timeout.Token);
        var saved = Decode<ReadingStatus>((await stream.Reader.ReadAsync(timeout.Token)).Value);
        if (saved.Synthesis?.Voice != voice)
            throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeVoiceMismatchRefresh]);
        return saved;
    }

    public async Task<ReadingPlan> Plan(ReadingTarget target, CancellationToken ct) =>
        Decode<ReadingPlan>(await rpc.CallRawAsync(RemoteEndpoint.ReadAloud.Plan, new { target }, ct));

    public Task<MuxStreamHandle> Sample(string voice, string language, CancellationToken ct) =>
        mux.OpenStreamAsync(RemoteEndpoint.ReadAloud.Sample, new { request = new { voice, language } }, ct);

    public Task<MuxStreamHandle> Synthesize(ReadingTarget target, ReadingPlan plan, ReadingSegment segment, CancellationToken ct) =>
        mux.OpenStreamAsync(RemoteEndpoint.ReadAloud.Synthesize, new
        {
            request = new { target.SessionId, target.MessageId, plan.Seq, segment.Start, segment.End, plan.Voice }
        }, ct);

    public static async Task<byte[]> Receive(Task<MuxStreamHandle> opening, int rate, CancellationToken ct)
    {
        await using var stream = await opening;
        using var pcm = new MemoryStream();
        await foreach (var frame in stream.Reader.ReadAllAsync(ct))
        {
            ct.ThrowIfCancellationRequested();
            var bytes = frame.Value.GetProperty("pcm").GetBytesFromBase64();
            if (bytes.Length % 2 != 0) throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeIncompleteAudioFrame]);
            pcm.Write(bytes);
        }
        return VoiceWave.Wrap(pcm.GetBuffer().AsSpan(0, (int)pcm.Length), rate);
    }
}
