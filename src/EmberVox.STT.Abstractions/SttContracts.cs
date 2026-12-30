namespace EmberVox.STT.Abstractions;

public enum ExecutionMode
{
    HybridAuto,
    OfflineOnly,
    CloudOnly
}

public enum WriteLanguageMode
{
    English,
    AsSpoken
}

public enum CloudSttProviderKind
{
    Gemini,
    Nvidia,
    Groq,
    OpenAi,
    Deepgram,
    LocalWhisper,
    CustomOpenAiCompatible
}

public enum RewriteProviderKind
{
    Off,
    SinglePassSkipStage2,
    Gemini,
    Nvidia,
    GroqLlama,
    OpenAi,
    LocalOllama
}

public sealed record RemoteModelInfo(
    string Id,
    string DisplayName,
    string Category,
    bool IsCurated = false);

public enum VocabMatchMode
{
    WhenItFits,
    Always
}

public sealed record HeardAsEntry(
    string HeardAs,
    VocabMatchMode Mode = VocabMatchMode.WhenItFits);

public sealed record VocabEntry(
    string Id,
    string ShouldBe,
    List<HeardAsEntry> HeardAs,
    string? Note = null,
    string? ScopeApp = null,
    bool IsEnabled = true);

public sealed record SttRequest(
    WriteLanguageMode WriteMode,
    IReadOnlyList<VocabEntry> Vocabulary,
    string? PreferredLanguageCode = null,
    string? ActiveAppName = null,
    bool EnableWordTimestamps = false);

public sealed record SttResult(
    string Text,
    string? DetectedLanguage,
    double? Confidence,
    TimeSpan Latency,
    string ProviderId,
    bool UsedOfflineFallback = false,
    bool SinglePassHandledRewrite = false,
    int FillersCleaned = 0);

public sealed record RewriteRequest(
    string RawTranscript,
    WriteLanguageMode WriteMode,
    IReadOnlyList<VocabEntry> Vocabulary,
    string? ActiveAppName = null,
    string? DetectedLanguage = null);

public sealed record RewriteResult(
    string Text,
    int FillersCleaned,
    string? DetectedLanguage,
    TimeSpan Latency,
    string ProviderId,
    bool AppliedLlmRewrite);

public sealed record ProviderHealthStatus(
    bool IsHealthy,
    string Message,
    TimeSpan? Latency = null);

public sealed record LocalModelInfo(
    string Id,
    string DisplayName,
    string FileName,
    string DownloadUrl,
    long ExpectedSizeBytes,
    string Description,
    bool IsDownloaded = false,
    string? LocalPath = null,
    long ActualSizeBytes = 0);

public interface ISttProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    bool IsOfflineLocal { get; }

    Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default);

    Task<SttResult> TranscribeAsync(
        ReadOnlyMemory<float> mono16kSamples,
        byte[] wav16kPcm16Bytes,
        SttRequest request,
        CancellationToken ct = default);
}

public interface ITextRewriteProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    bool IsOfflineLocal { get; }

    Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default);

    Task<RewriteResult> RewriteAsync(
        RewriteRequest request,
        CancellationToken ct = default);
}
