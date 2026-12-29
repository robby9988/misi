using Misi.Native.Core.Experience;
using System.Buffers.Binary;

namespace Misi.Native.Core.VoiceNative;

/// <summary>Converts Windows WAV chunks to the Host's fixed 44-byte header and wraps playback PCM.</summary>
public static class VoiceWave
{
    public static int SampleLimit(int maxBytes, double seconds)
    {
        if (maxBytes < 46 || !double.IsFinite(seconds) || seconds < 1)
            throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeInvalidRecordingLimit]);
        return (int)Math.Min((maxBytes - 44) / 2, Math.Floor(seconds * 16000));
    }

    public static byte[] Recording(ReadOnlySpan<byte> wave, int sampleLimit, bool stoppedAtLimit = false)
    {
        if (wave.Length < 12 || !wave[..4].SequenceEqual("RIFF"u8) || !wave[8..12].SequenceEqual("WAVE"u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(wave[4..]) != wave.Length - 8)
            throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeIncompleteRecording]);

        var chunks = wave[12..];
        bool pcm = false;
        while (chunks.Length >= 8)
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(chunks[4..]);
            if (size < 0 || size > chunks.Length - 8) break;
            var data = chunks.Slice(8, size);
            if (chunks[..4].SequenceEqual("fmt "u8))
            {
                pcm = size >= 16 && data[2..16].SequenceEqual(Format[2..])
                    && (data[..2].SequenceEqual(Format[..2]) ||
                        (size >= 40 && BinaryPrimitives.ReadUInt16LittleEndian(data) == 0xfffe
                         && new Guid(data[24..40]) == new Guid("00000001-0000-0010-8000-00aa00389b71")));
            }
            if (chunks[..4].SequenceEqual("data"u8) && pcm)
            {
                if (size % 2 != 0) throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeIncompleteAudioSamples]);
                if (size / 2 > sampleLimit)
                {
                    if (!stoppedAtLimit) throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeRecordingTooLongTryAShorterClip]);
                    // StopRecordAsync can flush a final buffer beyond the timer deadline.
                    data = data[..checked(sampleLimit * 2)];
                }
                return Wrap(data, 16000);
            }
            var next = 8 + size + (size & 1);
            if (next > chunks.Length) break;
            chunks = chunks[next..];
        }
        throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeUseAMicrophoneSupportingKhzMonoPcm]);
    }

    private static ReadOnlySpan<byte> Format => [1, 0, 1, 0, 128, 62, 0, 0, 0, 125, 0, 0, 2, 0, 16, 0];

    public static byte[] Wrap(ReadOnlySpan<byte> pcm, int rate)
    {
        if (pcm.IsEmpty || pcm.Length % 2 != 0 || rate <= 0)
            throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeInvalidAudioSample]);
        var wave = new byte[checked(44 + pcm.Length)];
        "RIFF"u8.CopyTo(wave);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(4), wave.Length - 8);
        "WAVEfmt "u8.CopyTo(wave.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(16), 16);
        Format.CopyTo(wave.AsSpan(20));
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(24), rate);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(28), checked(rate * 2));
        "data"u8.CopyTo(wave.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(40), pcm.Length);
        pcm.CopyTo(wave.AsSpan(44));
        return wave;
    }
}
