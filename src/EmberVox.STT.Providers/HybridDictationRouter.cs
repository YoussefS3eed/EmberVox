using EmberVox.STT.Abstractions;

namespace EmberVox.STT.Providers;

public sealed record HybridRouteResult(
    SttResult SttResult,
    RewriteResult? RewriteResult,
    string FinalText,
    int FillersCleaned,
    bool UsedOfflineFallback,
    string? FallbackReason);

public sealed class HybridDictationRouter
{
    private readonly ISttProvider? _cloudStt;
    private readonly ISttProvider? _offlineStt;
    private readonly ITextRewriteProvider? _rewriteProvider;
    private readonly ExecutionMode _mode;

    public HybridDictationRouter(
        ExecutionMode mode,
        ISttProvider? cloudStt,
        ISttProvider? offlineStt,
        ITextRewriteProvider? rewriteProvider = null)
    {
        _mode = mode;
        _cloudStt = cloudStt;
        _offlineStt = offlineStt;
        _rewriteProvider = rewriteProvider;
    }

    public async Task<HybridRouteResult> TranscribeAndRewriteAsync(
        ReadOnlyMemory<float> mono16kSamples,
        byte[] wav16kPcm16Bytes,
        SttRequest request,
        CancellationToken ct = default)
    {
        SttResult sttResult;
        bool usedFallback = false;
        string? fallbackReason = null;

        switch (_mode)
        {
            case ExecutionMode.OfflineOnly:
                if (_offlineStt is null)
                    throw new InvalidOperationException("Offline Whisper engine is not configured.");
                sttResult = await _offlineStt.TranscribeAsync(mono16kSamples, wav16kPcm16Bytes, request, ct).ConfigureAwait(false);
                usedFallback = false;
                break;

            case ExecutionMode.CloudOnly:
                if (_cloudStt is null)
                    throw new InvalidOperationException("Cloud STT provider is not configured. Add an API key in Settings → Engine.");
                sttResult = await _cloudStt.TranscribeAsync(mono16kSamples, wav16kPcm16Bytes, request, ct).ConfigureAwait(false);
                break;

            case ExecutionMode.HybridAuto:
            default:
                if (_cloudStt is not null)
                {
                    try
                    {
                        sttResult = await _cloudStt.TranscribeAsync(mono16kSamples, wav16kPcm16Bytes, request, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        if (_offlineStt is null)
                            throw;

                        fallbackReason = $"Cloud unavailable ({ex.Message}); fell back to offline whisper.cpp.";
                        sttResult = await _offlineStt.TranscribeAsync(mono16kSamples, wav16kPcm16Bytes, request, ct).ConfigureAwait(false);
                        usedFallback = true;
                        sttResult = sttResult with { UsedOfflineFallback = true };
                    }
                }
                else if (_offlineStt is not null)
                {
                    fallbackReason = "No cloud API key configured; using offline whisper.cpp.";
                    sttResult = await _offlineStt.TranscribeAsync(mono16kSamples, wav16kPcm16Bytes, request, ct).ConfigureAwait(false);
                    usedFallback = true;
                    sttResult = sttResult with { UsedOfflineFallback = true };
                }
                else
                {
                    throw new InvalidOperationException("Neither a cloud API key nor an offline Whisper model is configured.");
                }
                break;
        }

        if (string.IsNullOrWhiteSpace(sttResult.Text))
        {
            return new HybridRouteResult(sttResult, null, string.Empty, 0, usedFallback, fallbackReason);
        }

        // Stage 2 LLM Rewrite:
        // - Skip if Stage 1 already performed single-pass cleanup/rewrite (e.g. Gemini Direct).
        // - Skip cloud rewrite if OfflineOnly and rewrite isn't local.
        // - Still runs if Stage 1 fell back from e.g. NVIDIA STT 404 -> Offline Whisper in HybridAuto!
        RewriteResult? rewriteResult = null;
        if (!sttResult.SinglePassHandledRewrite &&
            _rewriteProvider is not null &&
            (_mode != ExecutionMode.OfflineOnly || _rewriteProvider.IsOfflineLocal))
        {
            try
            {
                var rwReq = new RewriteRequest(
                    RawTranscript: sttResult.Text,
                    WriteMode: request.WriteMode,
                    Vocabulary: request.Vocabulary,
                    ActiveAppName: request.ActiveAppName,
                    DetectedLanguage: sttResult.DetectedLanguage);

                rewriteResult = await _rewriteProvider.RewriteAsync(rwReq, ct).ConfigureAwait(false);
            }
            catch
            {
                // Keep Stage 1 transcript cleanly if Stage 2 rewrite fails
                rewriteResult = null;
            }
        }

        var finalText = rewriteResult is not null && !string.IsNullOrWhiteSpace(rewriteResult.Text)
            ? rewriteResult.Text
            : sttResult.Text;

        var fillersCleaned = rewriteResult?.FillersCleaned ?? sttResult.FillersCleaned;

        return new HybridRouteResult(
            SttResult: sttResult,
            RewriteResult: rewriteResult,
            FinalText: finalText,
            FillersCleaned: fillersCleaned,
            UsedOfflineFallback: usedFallback,
            FallbackReason: fallbackReason);
    }
}
