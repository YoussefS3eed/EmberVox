using EmberVox.STT.Abstractions;
using EmberVox.STT.Providers;
using Xunit;

namespace EmberVox.Tests;

public sealed class HybridDictationRouterTests
{
    private sealed class FakeStt : ISttProvider
    {
        private readonly bool _fail;
        private readonly string _text;
        public int CallCount { get; private set; }
        public string ProviderId { get; }
        public string DisplayName => ProviderId;
        public bool IsOfflineLocal { get; }

        public FakeStt(string id, bool isOffline, string text, bool fail = false)
        {
            ProviderId = id;
            IsOfflineLocal = isOffline;
            _text = text;
            _fail = fail;
        }

        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default) =>
            Task.FromResult(new ProviderHealthStatus(!_fail, "ok"));

        public Task<SttResult> TranscribeAsync(ReadOnlyMemory<float> mono16kSamples, byte[] wav16kPcm16Bytes, SttRequest request, CancellationToken ct = default)
        {
            CallCount++;
            if (_fail) throw new HttpRequestException("Network unreachable");
            return Task.FromResult(new SttResult(_text, "en", 0.99, TimeSpan.FromMilliseconds(50), ProviderId, IsOfflineLocal));
        }
    }

    [Fact]
    public async Task HybridAuto_UsesCloudWhenAvailable()
    {
        var cloud = new FakeStt("groq", false, "cloud transcript");
        var offline = new FakeStt("whisper-local", true, "offline transcript");
        var router = new HybridDictationRouter(ExecutionMode.HybridAuto, cloud, offline);

        var result = await router.TranscribeAndRewriteAsync(new float[1600], [], new SttRequest(WriteLanguageMode.English, []));
        Assert.Equal("cloud transcript", result.FinalText);
        Assert.False(result.UsedOfflineFallback);
        Assert.Equal(1, cloud.CallCount);
        Assert.Equal(0, offline.CallCount);
    }

    [Fact]
    public async Task HybridAuto_FallsBackToOfflineWhenCloudFails()
    {
        var cloud = new FakeStt("groq", false, "", fail: true);
        var offline = new FakeStt("whisper-local", true, "offline fallback ok");
        var router = new HybridDictationRouter(ExecutionMode.HybridAuto, cloud, offline);

        var result = await router.TranscribeAndRewriteAsync(new float[1600], [], new SttRequest(WriteLanguageMode.English, []));
        Assert.Equal("offline fallback ok", result.FinalText);
        Assert.True(result.UsedOfflineFallback);
        Assert.Equal(1, cloud.CallCount);
        Assert.Equal(1, offline.CallCount);
    }

    private sealed class FakeRewrite : ITextRewriteProvider
    {
        public int CallCount { get; private set; }
        public string ProviderId => "nvidia-rewrite";
        public string DisplayName => "Fake Rewrite";
        public bool IsOfflineLocal => false;

        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default) =>
            Task.FromResult(new ProviderHealthStatus(true, "ok"));

        public Task<RewriteResult> RewriteAsync(RewriteRequest request, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(new RewriteResult($"rewritten: {request.RawTranscript}", 2, "en", TimeSpan.FromMilliseconds(20), ProviderId, true));
        }
    }

    [Fact]
    public async Task OfflineOnly_NeverTouchesCloudProvider()
    {
        var cloud = new FakeStt("groq", false, "cloud transcript");
        var offline = new FakeStt("whisper-local", true, "strictly offline");
        var router = new HybridDictationRouter(ExecutionMode.OfflineOnly, cloud, offline);

        var result = await router.TranscribeAndRewriteAsync(new float[1600], [], new SttRequest(WriteLanguageMode.English, []));
        Assert.Equal("strictly offline", result.FinalText);
        Assert.Equal(0, cloud.CallCount);
        Assert.Equal(1, offline.CallCount);
    }

    [Fact]
    public async Task SinglePassGemini_SkipsRedundantStage2Rewrite()
    {
        var geminiSinglePass = new SinglePassFakeStt("gemini:gemini-2.5-flash", "clean gemini output", fillers: 3);
        var rewrite = new FakeRewrite();
        var router = new HybridDictationRouter(ExecutionMode.HybridAuto, geminiSinglePass, null, rewrite);

        var result = await router.TranscribeAndRewriteAsync(new float[1600], [], new SttRequest(WriteLanguageMode.English, []));
        Assert.Equal("clean gemini output", result.FinalText);
        Assert.Equal(3, result.FillersCleaned);
        Assert.Equal(0, rewrite.CallCount);
    }

    [Fact]
    public async Task NvidiaSttFailure_FallsBackToOfflineWhisper_StillRunsNvidiaStage2Rewrite()
    {
        var nvidiaStt = new FakeStt("nvidia:parakeet", false, "", fail: true);
        var offlineWhisper = new FakeStt("whisper-local", true, "raw whisper text");
        var nvidiaRewrite = new FakeRewrite();
        var router = new HybridDictationRouter(ExecutionMode.HybridAuto, nvidiaStt, offlineWhisper, nvidiaRewrite);

        var result = await router.TranscribeAndRewriteAsync(new float[1600], [], new SttRequest(WriteLanguageMode.English, []));
        Assert.True(result.UsedOfflineFallback);
        Assert.Equal(1, nvidiaStt.CallCount);
        Assert.Equal(1, offlineWhisper.CallCount);
        Assert.Equal(1, nvidiaRewrite.CallCount);
        Assert.Equal("rewritten: raw whisper text", result.FinalText);
        Assert.Equal(2, result.FillersCleaned);
    }

    private sealed class SinglePassFakeStt : ISttProvider
    {
        private readonly string _text;
        private readonly int _fillers;
        public string ProviderId { get; }
        public string DisplayName => ProviderId;
        public bool IsOfflineLocal => false;

        public SinglePassFakeStt(string id, string text, int fillers)
        {
            ProviderId = id;
            _text = text;
            _fillers = fillers;
        }

        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default) =>
            Task.FromResult(new ProviderHealthStatus(true, "ok"));

        public Task<SttResult> TranscribeAsync(ReadOnlyMemory<float> mono16kSamples, byte[] wav16kPcm16Bytes, SttRequest request, CancellationToken ct = default) =>
            Task.FromResult(new SttResult(_text, "en", 0.99, TimeSpan.FromMilliseconds(40), ProviderId, false, SinglePassHandledRewrite: true, FillersCleaned: _fillers));
    }
}
