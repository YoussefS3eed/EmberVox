using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EmberVox.STT.Abstractions;

namespace EmberVox.STT.Providers;

public static class NvidiaCatalog
{
    public const string BaseUrl = "https://integrate.api.nvidia.com/v1";
    public const string DefaultSttModel = "openai/whisper-large-v3";
    public const string DefaultRewriteModel = "nvidia/nemotron-3-ultra-550b-a55b";

    public static IReadOnlyList<RemoteModelInfo> CuratedAsrModels { get; } =
    [
        new("nvidia/nemotron-3-nano-omni-30b-a3b-reasoning", "nvidia/nemotron-3-nano-omni-30b-a3b-reasoning (Live omni · chat input_audio)", "asr", true),
        new("openai/whisper-large-v3", "openai/whisper-large-v3 (Legacy /audio/transcriptions)", "asr", true)
    ];

    public static IReadOnlyList<RemoteModelInfo> CuratedLlmModels { get; } =
    [
        new("nvidia/nemotron-3-ultra-550b-a55b", "nvidia/nemotron-3-ultra-550b-a55b (Default · verified live · BAUS PASS)", "llm", true),
        new("qwen/qwen4-35b-a3b", "qwen/qwen4-35b-a3b (Verified live)", "llm", true),
        new("nvidia/nemotron-3-nano-omni-30b-a3b-reasoning", "nvidia/nemotron-3-nano-omni-30b-a3b-reasoning (Live · omni)", "llm", true),
        new("nvidia/nemotron-3.5-lightning-30b-a3b", "nvidia/nemotron-3.5-lightning-30b-a3b (Live · MoE)", "llm", true),
        new("nvidia/nemotron-3.5-super-vl-120b-a12b", "nvidia/nemotron-3.5-super-vl-120b-a12b (Live · VL)", "llm", true)
    ];

    public static async Task<IReadOnlyList<RemoteModelInfo>> FetchModelsAsync(
        string apiKey,
        string? categoryFilter = null,
        HttpClient? httpClient = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("NVIDIA API key (nvapi-...) is required to fetch live models.");

        var client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/models");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"NVIDIA models API failed ({(int)resp.StatusCode}): {Truncate(body, 220)}");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<RemoteModelInfo>();

        var curated = string.Equals(categoryFilter, "asr", StringComparison.OrdinalIgnoreCase)
            ? CuratedAsrModels
            : string.Equals(categoryFilter, "llm", StringComparison.OrdinalIgnoreCase)
                ? CuratedLlmModels
                : CuratedAsrModels.Concat(CuratedLlmModels).ToList();

        foreach (var c in curated)
        {
            if (seen.Add(c.Id))
                results.Add(c);
        }

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in dataArr.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                    continue;

                var cat = IsLikelyAsrModel(id) ? "asr" : "llm";
                if (!string.IsNullOrWhiteSpace(categoryFilter) &&
                    !string.Equals(cat, categoryFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                results.Add(new RemoteModelInfo(id, id, cat, IsCurated: false));
            }
        }

        return results;
    }

    public static bool IsLikelyAsrModel(string modelId)
    {
        var lower = modelId.ToLowerInvariant();
        return lower.Contains("whisper") || lower.Contains("parakeet") || lower.Contains("canary") ||
               lower.Contains("asr") || lower.Contains("riva") || lower.Contains("conformer") ||
               lower.Contains("omni");
    }

    public static string StripThinkTags(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var stripped = Regex.Replace(text, @"<think>.*?</think>", string.Empty,
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        return stripped.Trim();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";
}

public sealed class NvidiaSttProvider : ISttProvider
{
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _modelId;

    public NvidiaSttProvider(string apiKey, string? modelId = null, HttpClient? httpClient = null)
    {
        _apiKey = apiKey.Trim();
        _modelId = string.IsNullOrWhiteSpace(modelId) ? NvidiaCatalog.DefaultSttModel : modelId.Trim();
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
    }

    public string ProviderId => $"nvidia:{_modelId}";
    public string DisplayName => $"NVIDIA NIM STT ({_modelId})";
    public bool IsOfflineLocal => false;

    public async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
            return new ProviderHealthStatus(false, "NVIDIA API key (nvapi-...) is missing.");

        var sw = Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{NvidiaCatalog.BaseUrl}/models");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
            sw.Stop();
            return resp.IsSuccessStatusCode
                ? new ProviderHealthStatus(true, $"NVIDIA NIM API reachable ({sw.ElapsedMilliseconds} ms) · {_modelId}", sw.Elapsed)
                : new ProviderHealthStatus(false, $"NVIDIA NIM HTTP {(int)resp.StatusCode}: {resp.ReasonPhrase}", sw.Elapsed);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ProviderHealthStatus(false, $"NVIDIA NIM unreachable: {ex.Message}", sw.Elapsed);
        }
    }

    public async Task<SttResult> TranscribeAsync(
        ReadOnlyMemory<float> mono16kSamples,
        byte[] wav16kPcm16Bytes,
        SttRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
            throw new InvalidOperationException("NVIDIA API key is not configured.");

        var sw = Stopwatch.StartNew();
        if (_modelId.Contains("omni", StringComparison.OrdinalIgnoreCase))
        {
            var omniPrompt = request.WriteMode == WriteLanguageMode.English
                ? "Transcribe this audio cleanly into natural English text only. Do not include reasoning or explanation."
                : "Transcribe this audio accurately in its original language(s), keeping Arabic in Arabic script and English words in Latin script. Return only the transcript.";
            var omniPayload = JsonSerializer.Serialize(new
            {
                model = _modelId,
                temperature = 0.0,
                max_tokens = 1024,
                messages = new object[]
                {
                    new
                    {
                        role = "user",
                        content = new object[]
                        {
                            new { type = "text", text = omniPrompt },
                            new { type = "input_audio", input_audio = new { data = Convert.ToBase64String(wav16kPcm16Bytes), format = "wav" } }
                        }
                    }
                }
            });
            using var omniReq = new HttpRequestMessage(HttpMethod.Post, $"{NvidiaCatalog.BaseUrl}/chat/completions")
            {
                Content = new StringContent(omniPayload, Encoding.UTF8, "application/json")
            };
            omniReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            using var omniResp = await _httpClient.SendAsync(omniReq, ct).ConfigureAwait(false);
            var omniBody = await omniResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!omniResp.IsSuccessStatusCode)
                throw new HttpRequestException($"NVIDIA omni STT failed ({(int)omniResp.StatusCode}) on {_modelId}");

            using var omniDoc = JsonDocument.Parse(omniBody);
            var omniText = omniDoc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
            omniText = NvidiaCatalog.StripThinkTags(omniText);
            sw.Stop();
            return new SttResult(
                Text: omniText.Trim(),
                DetectedLanguage: request.WriteMode == WriteLanguageMode.English ? "en" : null,
                Confidence: null,
                Latency: sw.Elapsed,
                ProviderId: ProviderId,
                UsedOfflineFallback: false);
        }

        using var form = new MultipartFormDataContent();
        var audioContent = new ByteArrayContent(wav16kPcm16Bytes);
        audioContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audioContent, "file", "audio.wav");
        form.Add(new StringContent(_modelId), "model");
        form.Add(new StringContent("json"), "response_format");

        var prompt = RewritePromptBuilder.BuildVocabPromptHint(request.Vocabulary);
        if (!string.IsNullOrWhiteSpace(prompt))
            form.Add(new StringContent(prompt), "prompt");

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{NvidiaCatalog.BaseUrl}/audio/transcriptions")
        {
            Content = form
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"NVIDIA STT failed ({(int)resp.StatusCode}) on {_modelId}");

        string text = string.Empty;
        string? lang = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("text", out var tProp))
                text = tProp.GetString() ?? string.Empty;
            if (doc.RootElement.TryGetProperty("language", out var lProp))
                lang = lProp.GetString();
        }
        catch
        {
            text = body.Trim();
        }

        sw.Stop();
        return new SttResult(
            Text: text.Trim(),
            DetectedLanguage: lang,
            Confidence: null,
            Latency: sw.Elapsed,
            ProviderId: ProviderId,
            UsedOfflineFallback: false);
    }
}

public sealed class NvidiaRewriteProvider : ITextRewriteProvider
{
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _modelId;

    public NvidiaRewriteProvider(string apiKey, string? modelId = null, HttpClient? httpClient = null)
    {
        _apiKey = apiKey.Trim();
        _modelId = string.IsNullOrWhiteSpace(modelId) ? NvidiaCatalog.DefaultRewriteModel : modelId.Trim();
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
    }

    public string ProviderId => $"nvidia-rewrite:{_modelId}";
    public string DisplayName => $"NVIDIA NIM Rewrite ({_modelId})";
    public bool IsOfflineLocal => false;

    public async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
            return new ProviderHealthStatus(false, "NVIDIA API key (nvapi-...) is missing.");

        var sw = Stopwatch.StartNew();
        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                model = _modelId,
                temperature = 0.0,
                max_tokens = 12,
                stream = false,
                messages = new[] { new { role = "user", content = "Reply with OK only." } }
            });

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{NvidiaCatalog.BaseUrl}/chat/completions")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

            using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            sw.Stop();

            if (!resp.IsSuccessStatusCode)
                return new ProviderHealthStatus(false, $"NVIDIA HTTP {(int)resp.StatusCode} ({_modelId}): {Truncate(body, 200)}", sw.Elapsed);

            using var doc = JsonDocument.Parse(body);
            var reply = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
            reply = NvidiaCatalog.StripThinkTags(reply);
            return new ProviderHealthStatus(true, $"NVIDIA {_modelId} OK ({sw.ElapsedMilliseconds} ms) · \"{reply}\"", sw.Elapsed);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ProviderHealthStatus(false, $"NVIDIA unreachable: {ex.Message}", sw.Elapsed);
        }
    }

    public async Task<RewriteResult> RewriteAsync(RewriteRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.RawTranscript))
            return new RewriteResult(string.Empty, 0, request.DetectedLanguage, TimeSpan.Zero, ProviderId, false);

        if (string.IsNullOrWhiteSpace(_apiKey))
            throw new InvalidOperationException("NVIDIA API key is not configured.");

        var sw = Stopwatch.StartNew();
        var payload = JsonSerializer.Serialize(new
        {
            model = _modelId,
            temperature = 0.2,
            stream = false,
            messages = new object[]
            {
                new { role = "system", content = RewritePromptBuilder.BuildSystemPrompt(request) },
                new { role = "user", content = request.RawTranscript }
            }
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{NvidiaCatalog.BaseUrl}/chat/completions")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"NVIDIA rewrite failed ({(int)resp.StatusCode}) on {_modelId}");

        using var doc = JsonDocument.Parse(body);
        var rawContent = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? request.RawTranscript;

        var cleanedContent = NvidiaCatalog.StripThinkTags(rawContent);
        var (text, fillers, lang) = RewritePromptBuilder.ParseRewriteJson(cleanedContent, request.RawTranscript);
        sw.Stop();

        return new RewriteResult(
            Text: text,
            FillersCleaned: fillers,
            DetectedLanguage: lang ?? request.DetectedLanguage,
            Latency: sw.Elapsed,
            ProviderId: ProviderId,
            AppliedLlmRewrite: true);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";
}
