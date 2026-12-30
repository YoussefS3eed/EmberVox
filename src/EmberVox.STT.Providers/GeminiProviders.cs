using System.Diagnostics;
using System.Text;
using System.Text.Json;
using EmberVox.STT.Abstractions;

namespace EmberVox.STT.Providers;

public static class GeminiCatalog
{
    public const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta";
    public const string DefaultModel = "gemini-3.1-flash-lite";

    /// <summary>Shared pooled HttpClient so DNS/TLS connections stay warm across dictations.</summary>
    public static HttpClient SharedHttpClient { get; } = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
        EnableMultipleHttp2Connections = true
    })
    { Timeout = TimeSpan.FromSeconds(45) };

    public static bool SupportsZeroThinkingBudget(string modelId) =>
        modelId.Contains("gemini-2.5-flash", StringComparison.OrdinalIgnoreCase);

    public static object BuildGenerationConfig(string modelId, double temperature = 0.0, int? maxOutputTokens = null)
    {
        var cfg = new Dictionary<string, object> { ["temperature"] = temperature };
        if (maxOutputTokens.HasValue)
            cfg["maxOutputTokens"] = maxOutputTokens.Value;
        if (SupportsZeroThinkingBudget(modelId))
            cfg["thinkingConfig"] = new { thinkingBudget = 0 };
        return cfg;
    }

    public static IReadOnlyList<RemoteModelInfo> CuratedModels { get; } =
    [
        new("gemini-3.1-flash-lite", "gemini-3.1-flash-lite (Default · fastest verified audio + rewrite)", "multimodal", true),
        new("gemini-flash-lite-latest", "gemini-flash-lite-latest (Auto-updating Flash Lite)", "multimodal", true),
        new("gemini-3.5-flash-lite", "gemini-3.5-flash-lite (Fast multilingual)", "multimodal", true),
        new("gemini-3-flash-preview", "gemini-3-flash-preview (Best BAUS vs boss context accuracy)", "multimodal", true),
        new("gemini-3.5-flash", "gemini-3.5-flash (Balanced)", "multimodal", true),
        new("gemini-flash-latest", "gemini-flash-latest (Auto-updating Flash)", "multimodal", true)
    ];

    public static async Task<IReadOnlyList<RemoteModelInfo>> FetchModelsAsync(
        string apiKey,
        HttpClient? httpClient = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Gemini API key is required to fetch live models.");

        var client = httpClient ?? SharedHttpClient;
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/models?pageSize=200");
        req.Headers.Add("x-goog-api-key", apiKey.Trim());

        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Gemini models API failed ({(int)resp.StatusCode}): {ExtractErrorMessage(body)}");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<RemoteModelInfo>();

        // Curated first
        foreach (var c in CuratedModels)
        {
            if (seen.Add(c.Id))
                results.Add(c);
        }

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("models", out var modelsArr) && modelsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in modelsArr.EnumerateArray())
            {
                var supportsGenerate = false;
                if (m.TryGetProperty("supportedGenerationMethods", out var methods) && methods.ValueKind == JsonValueKind.Array)
                {
                    foreach (var method in methods.EnumerateArray())
                    {
                        if (string.Equals(method.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase))
                        {
                            supportsGenerate = true;
                            break;
                        }
                    }
                }
                if (!supportsGenerate) continue;

                var rawName = m.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(rawName)) continue;
                var id = rawName.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                    ? rawName["models/".Length..]
                    : rawName;

                if (!seen.Add(id)) continue;

                var display = m.TryGetProperty("displayName", out var dProp) ? dProp.GetString() : null;
                results.Add(new RemoteModelInfo(
                    Id: id,
                    DisplayName: string.IsNullOrWhiteSpace(display) ? id : $"{id} ({display})",
                    Category: "multimodal",
                    IsCurated: false));
            }
        }

        return results;
    }

    internal static string ExtractErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "Empty error response.";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var msg))
            {
                return msg.GetString() ?? body;
            }
        }
        catch { /* fallback */ }
        return body.Length <= 260 ? body : body[..260] + "...";
    }

    internal static string ExtractCandidateText(string body)
    {
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates) ||
            candidates.ValueKind != JsonValueKind.Array ||
            candidates.GetArrayLength() == 0)
        {
            return string.Empty;
        }

        var cand = candidates[0];
        if (!cand.TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("text", out var tProp) && tProp.ValueKind == JsonValueKind.String)
            {
                sb.Append(tProp.GetString());
            }
        }
        return sb.ToString().Trim();
    }
}

public sealed class GeminiSttProvider : ISttProvider
{
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _modelId;
    private readonly bool _singlePassRewrite;

    public GeminiSttProvider(
        string apiKey,
        string? modelId = null,
        bool singlePassRewrite = true,
        HttpClient? httpClient = null)
    {
        _apiKey = apiKey.Trim();
        _modelId = NormalizeModelId(modelId);
        _singlePassRewrite = singlePassRewrite;
        _httpClient = httpClient ?? GeminiCatalog.SharedHttpClient;
    }

    public string ProviderId => $"gemini:{_modelId}";
    public string DisplayName => $"Gemini ({_modelId})";
    public bool IsOfflineLocal => false;

    public async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
            return new ProviderHealthStatus(false, "Gemini API key is missing.");

        var sw = Stopwatch.StartNew();
        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                contents = new[]
                {
                    new { parts = new object[] { new { text = "Reply with OK only." } } }
                },
                generationConfig = GeminiCatalog.BuildGenerationConfig(_modelId, 0.0, 10)
            });

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{GeminiCatalog.BaseUrl}/models/{_modelId}:generateContent")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            req.Headers.Add("x-goog-api-key", _apiKey);

            using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            sw.Stop();

            if (!resp.IsSuccessStatusCode)
            {
                return new ProviderHealthStatus(
                    false,
                    $"Gemini HTTP {(int)resp.StatusCode} ({_modelId}): {GeminiCatalog.ExtractErrorMessage(body)}",
                    sw.Elapsed);
            }

            var reply = GeminiCatalog.ExtractCandidateText(body);
            return new ProviderHealthStatus(
                true,
                $"Gemini {_modelId} OK ({sw.ElapsedMilliseconds} ms) · \"{reply}\"",
                sw.Elapsed);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ProviderHealthStatus(false, $"Gemini unreachable: {ex.Message}", sw.Elapsed);
        }
    }

    public async Task<SttResult> TranscribeAsync(
        ReadOnlyMemory<float> mono16kSamples,
        byte[] wav16kPcm16Bytes,
        SttRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
            throw new InvalidOperationException("Gemini API key is not configured.");

        var sw = Stopwatch.StartNew();
        var prompt = _singlePassRewrite
            ? BuildSinglePassPrompt(request)
            : "Transcribe this audio accurately in its original language(s). Return ONLY the spoken words, keeping English technical terms in Latin script inside Arabic sentences.";

        var payload = JsonSerializer.Serialize(new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new { text = prompt },
                        new
                        {
                            inlineData = new
                            {
                                mimeType = "audio/wav",
                                data = Convert.ToBase64String(wav16kPcm16Bytes)
                            }
                        }
                    }
                }
            },
            generationConfig = GeminiCatalog.BuildGenerationConfig(_modelId, 0.0)
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{GeminiCatalog.BaseUrl}/models/{_modelId}:generateContent")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        req.Headers.Add("x-goog-api-key", _apiKey);

        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Gemini STT failed ({(int)resp.StatusCode}) on {_modelId}: {GeminiCatalog.ExtractErrorMessage(body)}");

        var rawText = GeminiCatalog.ExtractCandidateText(body);
        string finalText = rawText;
        int fillers = 0;
        string? detectedLang = request.WriteMode == WriteLanguageMode.English ? "en" : null;

        if (_singlePassRewrite)
        {
            var parsed = RewritePromptBuilder.ParseRewriteJson(rawText, rawText);
            finalText = parsed.Text;
            fillers = parsed.FillersCleaned;
            detectedLang = parsed.Language ?? detectedLang;
        }

        sw.Stop();
        return new SttResult(
            Text: finalText.Trim(),
            DetectedLanguage: detectedLang,
            Confidence: null,
            Latency: sw.Elapsed,
            ProviderId: ProviderId,
            UsedOfflineFallback: false,
            SinglePassHandledRewrite: _singlePassRewrite,
            FillersCleaned: fillers);
    }

    private static string BuildSinglePassPrompt(SttRequest request)
    {
        var sb = new StringBuilder();
        if (request.WriteMode == WriteLanguageMode.English)
        {
            sb.AppendLine("Listen to the attached audio (which may be Egyptian/Arabic dialect mixed with English words).");
            sb.AppendLine("Output ONLY clean, natural, idiomatic English text.");
            sb.AppendLine("NEVER output Arabic letters or Arabic transliterations of English words (never write things like 'واتس يور نيم').");
            sb.AppendLine("Remove speech fillers (umm, uh, يعني, اه, اممم) and resolve mid-sentence self-corrections.");
        }
        else
        {
            sb.AppendLine("Listen to the attached audio and transcribe each language in its own native script.");
            sb.AppendLine("Keep Arabic in Arabic letters and English words/names in English Latin letters (e.g., 'بعتّلك الـ link بتاع Figma على Slack').");
            sb.AppendLine("NEVER transliterate English words into Arabic letters and NEVER write Franco-Arabic.");
            sb.AppendLine("Remove speech fillers (umm, uh, يعني, اه, اممم) and resolve self-corrections.");
        }

        var rwReq = new RewriteRequest(
            RawTranscript: string.Empty,
            WriteMode: request.WriteMode,
            Vocabulary: request.Vocabulary,
            ActiveAppName: request.ActiveAppName);
        sb.Append(RewritePromptBuilder.BuildSystemPrompt(rwReq));
        return sb.ToString();
    }

    internal static string NormalizeModelId(string? modelId)
    {
        var m = string.IsNullOrWhiteSpace(modelId) ? GeminiCatalog.DefaultModel : modelId.Trim();
        return m.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? m["models/".Length..] : m;
    }
}

public sealed class GeminiRewriteProvider : ITextRewriteProvider
{
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _modelId;

    public GeminiRewriteProvider(
        string apiKey,
        string? modelId = null,
        HttpClient? httpClient = null)
    {
        _apiKey = apiKey.Trim();
        _modelId = GeminiSttProvider.NormalizeModelId(modelId);
        _httpClient = httpClient ?? GeminiCatalog.SharedHttpClient;
    }

    public string ProviderId => $"gemini-rewrite:{_modelId}";
    public string DisplayName => $"Gemini Rewrite ({_modelId})";
    public bool IsOfflineLocal => false;

    public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default) =>
        new GeminiSttProvider(_apiKey, _modelId, singlePassRewrite: false, _httpClient).CheckHealthAsync(ct);

    public async Task<RewriteResult> RewriteAsync(RewriteRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.RawTranscript))
            return new RewriteResult(string.Empty, 0, request.DetectedLanguage, TimeSpan.Zero, ProviderId, false);

        if (string.IsNullOrWhiteSpace(_apiKey))
            throw new InvalidOperationException("Gemini API key is not configured.");

        var sw = Stopwatch.StartNew();
        var payload = JsonSerializer.Serialize(new
        {
            systemInstruction = new
            {
                parts = new[] { new { text = RewritePromptBuilder.BuildSystemPrompt(request) } }
            },
            contents = new[]
            {
                new { parts = new[] { new { text = request.RawTranscript } } }
            },
            generationConfig = GeminiCatalog.BuildGenerationConfig(_modelId, 0.0)
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{GeminiCatalog.BaseUrl}/models/{_modelId}:generateContent")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        req.Headers.Add("x-goog-api-key", _apiKey);

        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Gemini rewrite failed ({(int)resp.StatusCode}): {GeminiCatalog.ExtractErrorMessage(body)}");

        var rawText = GeminiCatalog.ExtractCandidateText(body);
        var (text, fillers, lang) = RewritePromptBuilder.ParseRewriteJson(rawText, request.RawTranscript);
        sw.Stop();

        return new RewriteResult(
            Text: text,
            FillersCleaned: fillers,
            DetectedLanguage: lang ?? request.DetectedLanguage,
            Latency: sw.Elapsed,
            ProviderId: ProviderId,
            AppliedLlmRewrite: true);
    }
}
