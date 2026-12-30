using EmberVox.Core;
using Xunit;

namespace EmberVox.Tests;

public sealed class WavAudioCodecTests
{
    [Fact]
    public void EncodeAndDecode_16kMonoFloat32_RoundTripsCleanly()
    {
        const int sampleCount = 1600; // 100ms @ 16kHz
        var input = new float[sampleCount];
        for (int i = 0; i < sampleCount; i++)
            input[i] = 0.5f * MathF.Sin(2f * MathF.PI * 440f * i / 16000f);

        var wav = WavAudioCodec.EncodeFloat32ToWav16(input, 16000);
        Assert.Equal(44 + sampleCount * 2, wav.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));

        var decoded = WavAudioCodec.DecodeWav16ToFloat32(wav, out var rate);
        Assert.Equal(16000, rate);
        Assert.Equal(sampleCount, decoded.Length);

        for (int i = 0; i < sampleCount; i++)
            Assert.InRange(MathF.Abs(input[i] - decoded[i]), 0f, 0.001f);

        Assert.True(WavAudioCodec.ComputeRms(decoded) > 0.3f);
        Assert.False(WavAudioCodec.IsBitZero(decoded));
    }

    [Fact]
    public void TrimSilence_RemovesLeadingAndTrailingSilence_PreservesPadding()
    {
        const int sr = 16000;
        var total = sr * 3; // 1s silence + 1s tone + 1s silence
        var samples = new float[total];
        for (int i = sr; i < sr * 2; i++)
            samples[i] = 0.4f * MathF.Sin(2f * MathF.PI * 440f * i / sr);

        var trimmed = WavAudioCodec.TrimSilence(samples, sr, rmsThreshold: 0.008f, paddingMs: 120);

        // Should be roughly 1.24s (1s tone + 120ms lead + 120ms trail), well under original 3s
        Assert.InRange(trimmed.Length, (int)(sr * 1.15), (int)(sr * 1.35));
    }

    [Fact]
    public void TrimSilence_AllSilence_ReturnsEmpty()
    {
        var silence = new float[16000];
        var trimmed = WavAudioCodec.TrimSilence(silence, 16000);
        Assert.Empty(trimmed);
    }
}
