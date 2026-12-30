using System.Diagnostics;
using System.Text;
using EmberVox.STT.Abstractions;
using Whisper.net;

namespace EmberVox.STT.Providers;

public sealed class WhisperLocalSttProvider : ISttProvider, IDisposable
{
    private readonly WhisperModelManager _modelManager;
    private readonly Func<string?> _getSelectedModelId;
    private readonly SemaphoreSlim _loadLock = new(1, 1);

    private WhisperFactory? _factory;
    private string? _loadedModelPath;
    private bool _disposed;

    public WhisperLocalSttProvider(WhisperModelManager modelManager, Func<string?>? getSelectedModelId = null)
    {
        _modelManager = modelManager;
        _getSelectedModelId = getSelectedModelId ?? (() => "base");
    }

    public string ProviderId => "whisper-local";
    public string DisplayName => "Local whisper.cpp (Offline)";
    public bool IsOfflineLocal => true;

    public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        var model = _modelManager.GetDownloadedModel(_getSelectedModelId());
        if (model is null)
        {
            return Task.FromResult(new ProviderHealthStatus(
                false,
                "No offline Whisper model downloaded yet. Download one in Settings → Engine."));
        }

        return Task.FromResult(new ProviderHealthStatus(
            true,
            $"Ready offline ({model.DisplayName})"));
    }

    public async Task PreloadModelAsync(CancellationToken ct = default)
    {
        var model = _modelManager.GetDownloadedModel(_getSelectedModelId());
        if (model?.LocalPath is null) return;
        await EnsureFactoryAsync(model.LocalPath, ct).ConfigureAwait(false);
    }

    public async Task<SttResult> TranscribeAsync(
        ReadOnlyMemory<float> mono16kSamples,
        byte[] wav16kPcm16Bytes,
        SttRequest request,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var preferredId = _getSelectedModelId();

        // large-v3-turbo is distilled transcribe-only and does NOT support native Arabic->English translation.
        // When English output is requested offline, automatically prefer 'small' (or 'base') if downloaded!
        if (request.WriteMode == WriteLanguageMode.English &&
            !string.IsNullOrWhiteSpace(preferredId) &&
            preferredId.Contains("turbo", StringComparison.OrdinalIgnoreCase))
        {
            var translatable = _modelManager.GetDownloadedModel("small") ?? _modelManager.GetDownloadedModel("base");
            if (translatable is not null)
                preferredId = translatable.Id;
        }

        var model = _modelManager.GetDownloadedModel(preferredId)
                    ?? throw new InvalidOperationException("No offline Whisper model is downloaded. Download a model in Settings → Engine.");

        var factory = await EnsureFactoryAsync(model.LocalPath!, ct).ConfigureAwait(false);

        var builder = factory.CreateBuilder()
            .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, 8))
            .WithSingleSegment();

        if (!string.IsNullOrWhiteSpace(request.PreferredLanguageCode))
            builder.WithLanguage(request.PreferredLanguageCode);
        else
            builder.WithLanguageDetection();

        if (request.WriteMode == WriteLanguageMode.English)
            builder.WithTranslate();

        var prompt = BuildVocabularyPrompt(request.Vocabulary);
        if (!string.IsNullOrWhiteSpace(prompt))
            builder.WithPrompt(prompt);

        await using var processor = builder.Build();
        var sb = new StringBuilder();
        string? detectedLang = null;

        await foreach (var segment in processor.ProcessAsync(mono16kSamples, ct).ConfigureAwait(false))
        {
            if (!string.IsNullOrWhiteSpace(segment.Text))
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(segment.Text.Trim());
            }

            if (detectedLang is null && !string.IsNullOrWhiteSpace(segment.Language))
                detectedLang = segment.Language;
        }

        sw.Stop();
        return new SttResult(
            Text: sb.ToString().Trim(),
            DetectedLanguage: detectedLang ?? (request.WriteMode == WriteLanguageMode.English ? "en" : null),
            Confidence: null,
            Latency: sw.Elapsed,
            ProviderId: ProviderId,
            UsedOfflineFallback: true);
    }

    private async Task<WhisperFactory> EnsureFactoryAsync(string modelPath, CancellationToken ct)
    {
        if (_factory is not null && string.Equals(_loadedModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
            return _factory;

        await _loadLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_factory is not null && string.Equals(_loadedModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
                return _factory;

            _factory?.Dispose();
            _factory = WhisperFactory.FromPath(modelPath);
            _loadedModelPath = modelPath;
            return _factory;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    private static string? BuildVocabularyPrompt(IReadOnlyList<VocabEntry> vocab)
    {
        var terms = vocab
            .Where(v => v.IsEnabled && !string.IsNullOrWhiteSpace(v.ShouldBe))
            .Select(v => v.ShouldBe.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(40)
            .ToList();

        return terms.Count == 0 ? null : string.Join(", ", terms);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _factory?.Dispose();
        _factory = null;
        _loadLock.Dispose();
    }
}
