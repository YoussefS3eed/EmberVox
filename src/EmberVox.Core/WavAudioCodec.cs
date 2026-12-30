using System.Buffers.Binary;

namespace EmberVox.Core;

/// <summary>
/// Zero-dependency 16 kHz Mono Float32 &lt;-&gt; 16-bit PCM WAV codec + RMS &amp; bit-zero utilities.
/// </summary>
public static class WavAudioCodec
{
    public const int DefaultSampleRate = 16000;
    public const int MonoChannels = 1;
    public const int BitsPerSample = 16;

    public static byte[] EncodeFloat32ToWav16(ReadOnlySpan<float> samples, int sampleRate = DefaultSampleRate)
    {
        var dataByteLength = samples.Length * 2;
        var wav = new byte[44 + dataByteLength];
        var span = wav.AsSpan();

        // RIFF header
        "RIFF"u8.CopyTo(span[0..4]);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..8], 36 + dataByteLength);
        "WAVE"u8.CopyTo(span[8..12]);

        // fmt chunk
        "fmt "u8.CopyTo(span[12..16]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..20], 16); // PCM chunk size
        BinaryPrimitives.WriteInt16LittleEndian(span[20..22], 1);  // AudioFormat = PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..24], MonoChannels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..28], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..32], sampleRate * MonoChannels * (BitsPerSample / 8));
        BinaryPrimitives.WriteInt16LittleEndian(span[32..34], MonoChannels * (BitsPerSample / 8));
        BinaryPrimitives.WriteInt16LittleEndian(span[34..36], BitsPerSample);

        // data chunk
        "data"u8.CopyTo(span[36..40]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..44], dataByteLength);

        var offset = 44;
        for (int i = 0; i < samples.Length; i++)
        {
            var clamped = Math.Clamp(samples[i], -1.0f, 1.0f);
            short pcm = (short)Math.Round(clamped * short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(offset, 2), pcm);
            offset += 2;
        }

        return wav;
    }

    public static float[] DecodeWav16ToFloat32(ReadOnlySpan<byte> wavBytes, out int sampleRate)
    {
        if (wavBytes.Length < 44 || !wavBytes[0..4].SequenceEqual("RIFF"u8) || !wavBytes[8..12].SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Invalid WAV header.");

        sampleRate = BinaryPrimitives.ReadInt32LittleEndian(wavBytes[24..28]);
        var channels = BinaryPrimitives.ReadInt16LittleEndian(wavBytes[22..24]);
        var bits = BinaryPrimitives.ReadInt16LittleEndian(wavBytes[34..36]);
        if (bits != 16 || channels < 1)
            throw new NotSupportedException($"Unsupported WAV format: {bits}-bit, {channels}ch.");

        // Walk chunks to find 'data'
        int pos = 12;
        while (pos + 8 <= wavBytes.Length)
        {
            var chunkId = wavBytes.Slice(pos, 4);
            var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(wavBytes.Slice(pos + 4, 4));
            pos += 8;
            if (chunkId.SequenceEqual("data"u8))
            {
                var available = Math.Min(chunkSize, wavBytes.Length - pos);
                var frames = available / (2 * channels);
                var samples = new float[frames];
                for (int i = 0; i < frames; i++)
                {
                    float sum = 0f;
                    for (int c = 0; c < channels; c++)
                    {
                        var pcm = BinaryPrimitives.ReadInt16LittleEndian(wavBytes.Slice(pos + (i * channels + c) * 2, 2));
                        sum += pcm / 32768.0f;
                    }
                    samples[i] = sum / channels;
                }
                return samples;
            }
            pos += chunkSize + (chunkSize & 1);
        }

        throw new InvalidDataException("WAV data chunk not found.");
    }

    public static float ComputeRms(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0) return 0f;
        double sumSq = 0;
        for (int i = 0; i < samples.Length; i++)
            sumSq += samples[i] * samples[i];
        return (float)Math.Sqrt(sumSq / samples.Length);
    }

    public static bool IsBitZero(ReadOnlySpan<float> samples, float epsilon = 1e-6f)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            if (MathF.Abs(samples[i]) > epsilon)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Trims leading and trailing silence below <paramref name="rmsThreshold"/> using 20ms windows,
    /// preserving <paramref name="paddingMs"/> on each side so zero syllables are clipped.
    /// Returns original array if entire clip is silent or shorter than one window.
    /// </summary>
    public static float[] TrimSilence(
        float[] samples,
        int sampleRate = DefaultSampleRate,
        float rmsThreshold = 0.008f,
        int paddingMs = 120)
    {
        if (samples.Length == 0) return samples;
        var windowSize = Math.Max(1, sampleRate / 50); // 20ms window
        if (samples.Length <= windowSize) return samples;

        int firstVoiceIdx = -1;
        int lastVoiceIdx = -1;

        for (int offset = 0; offset < samples.Length; offset += windowSize)
        {
            var len = Math.Min(windowSize, samples.Length - offset);
            var rms = ComputeRms(samples.AsSpan(offset, len));
            if (rms >= rmsThreshold)
            {
                if (firstVoiceIdx < 0) firstVoiceIdx = offset;
                lastVoiceIdx = offset + len;
            }
        }

        if (firstVoiceIdx < 0 || lastVoiceIdx <= firstVoiceIdx)
            return []; // Entirely silent

        var padSamples = (sampleRate * Math.Max(0, paddingMs)) / 1000;
        var start = Math.Max(0, firstVoiceIdx - padSamples);
        var end = Math.Min(samples.Length, lastVoiceIdx + padSamples);

        if (start == 0 && end == samples.Length)
            return samples;

        var trimmed = new float[end - start];
        Array.Copy(samples, start, trimmed, 0, trimmed.Length);
        return trimmed;
    }
}
