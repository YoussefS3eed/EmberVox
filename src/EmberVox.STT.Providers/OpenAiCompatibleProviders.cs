using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EmberVox.STT.Abstractions;

namespace EmberVox.STT.Providers;

public sealed class OpenAiCompatibleSttProvider : ISttProvider
{
    private readonly HttpClient _httpClient;
    private readonly string _baseUrl;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly string _providerId;
    private readonly string _displayName;

    public OpenAiCompatibleSttProvider(
        string baseUrl,
        string apiKey,
        string model,
        string providerId = "openai",
        string displayName = "OpenAI Whisper",
        HttpClient? httpClient = null)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _apiKey = apiKey;
        _model = model;
        _providerId = providerId;
        _displayName = displayName;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
    }

    public string ProviderId => _providerId;
    public string DisplayName => _displayName;
    public bool IsOfflineLocal => _baseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase)
                                  || _baseUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase);

    public async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_apiKey) && !IsOfflineLocal)
            return new ProviderHealthStatus(false, $"{_displayName}: API key is missing.");

        var sw = Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/models");
            if (!string.IsNullOrWhiteSpace(_apiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

            using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
            sw.Stop();
            if (resp.IsSuccessStatusCode)
                return new ProviderHealthStatus(true, $"{_displayName} connected ({sw.ElapsedMilliseconds} ms)", sw.Elapsed);

            return new ProviderHealthStatus(false, $"{_displayName} returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).", sw.Elapsed);
        }
        catch (Exception ex)
        {
            return new ProviderHealthStatus(false, $"{_displayName} unreachable: {ex.Message}");
        }
    }

    public async Task<SttResult> TranscribeAsync(
        ReadOnlyMemory<float> mono16kSamples,
        byte[] wav16kPcm16Bytes,
        SttRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_apiKey) && !IsOfflineLocal)
            throw new InvalidOperationException($"{_displayName} API key is not configured.");

        var sw = Stopwatch.StartNew();
        var endpoint = request.WriteMode == WriteLanguageMode.English
            ? $"{_baseUrl}/audio/translations"
            : $"{_baseUrl}/audio/transcriptions";

        using var form = new MultipartFormDataContent();
        var audioContent = new ByteArrayContent(wav16kPcm16Bytes);
        audioContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audioContent, "file", "dictation.wav");
        form.Add(new StringContent(_model), "model");
        form.Add(new StringContent("verbose_json"), "response_format");

        var vocabPrompt = RewritePromptBuilder.BuildVocabPromptHint(request.Vocabulary);
        if (!string.IsNullOrWhiteSpace(vocabPrompt))
            form.Add(new StringContent(vocabPrompt), "prompt");

        if (request.WriteMode == WriteLanguageMode.AsSpoken && !string.IsNullOrWhiteSpace(request.PreferredLanguageCode))
            form.Add(new StringContent(request.PreferredLanguageCode), "language");

        using var httpReq = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = form };
        if (!string.IsNullOrWhiteSpace(_apiKey))
            httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        using var resp = await _httpClient.SendAsync(httpReq, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"{_displayName} STT failed ({(int)resp.StatusCode}): {Truncate(body, 280)}");

        string text = string.Empty;
        string? detectedLang = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("text", out var tProp))
                text = tProp.GetString() ?? string.Empty;
            if (doc.RootElement.TryGetProperty("language", out var lProp))
                detectedLang = lProp.GetString();
        }
        catch
        {
            text = body.Trim();
        }

        sw.Stop();
        return new SttResult(
            Text: text.Trim(),
            DetectedLanguage: detectedLang ?? (request.WriteMode == WriteLanguageMode.English ? "en" : null),
            Confidence: null,
            Latency: sw.Elapsed,
            ProviderId: _providerId,
            UsedOfflineFallback: false);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";
}

public sealed class OpenAiCompatibleRewriteProvider : ITextRewriteProvider
{
    private readonly HttpClient _httpClient;
    private readonly string _baseUrl;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly string _providerId;
    private readonly string _displayName;

    public OpenAiCompatibleRewriteProvider(
        string baseUrl,
        string apiKey,
        string model,
        string providerId = "openai-rewrite",
        string displayName = "OpenAI Rewrite",
        HttpClient? httpClient = null)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _apiKey = apiKey;
        _model = model;
        _providerId = providerId;
        _displayName = displayName;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public string ProviderId => _providerId;
    public string DisplayName => _displayName;
    public bool IsOfflineLocal => _baseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase)
                                  || _baseUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase);

    public async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_apiKey) && !IsOfflineLocal)
            return new ProviderHealthStatus(false, $"{_displayName}: API key is missing.");

        var sw = Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/models");
            if (!string.IsNullOrWhiteSpace(_apiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

            using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
            sw.Stop();
            return resp.IsSuccessStatusCode
                ? new ProviderHealthStatus(true, $"{_displayName} connected ({sw.ElapsedMilliseconds} ms)", sw.Elapsed)
                : new ProviderHealthStatus(false, $"{_displayName} HTTP {(int)resp.StatusCode}", sw.Elapsed);
        }
        catch (Exception ex)
        {
            return new ProviderHealthStatus(false, $"{_displayName} unreachable: {ex.Message}");
        }
    }

    public async Task<RewriteResult> RewriteAsync(RewriteRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.RawTranscript))
        {
            return new RewriteResult(string.Empty, 0, request.DetectedLanguage, TimeSpan.Zero, _providerId, false);
        }

        if (string.IsNullOrWhiteSpace(_apiKey) && !IsOfflineLocal)
            throw new InvalidOperationException($"{_displayName} API key is not configured.");

        var sw = Stopwatch.StartNew();
        var payload = JsonSerializer.Serialize(new
        {
            model = _model,
            temperature = 0.0,
            messages = new object[]
            {
                new { role = "system", content = RewritePromptBuilder.BuildSystemPrompt(request) },
                new { role = "user", content = request.RawTranscript }
            }
        });

        using var httpReq = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/chat/completions")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(_apiKey))
            httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        using var resp = await _httpClient.SendAsync(httpReq, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"{_displayName} rewrite failed ({(int)resp.StatusCode})");

        using var doc = JsonDocument.Parse(body);
        var content = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? request.RawTranscript;

        var (text, fillers, lang) = RewritePromptBuilder.ParseRewriteJson(content, request.RawTranscript);
        sw.Stop();
        return new RewriteResult(
            Text: text,
            FillersCleaned: fillers,
            DetectedLanguage: lang ?? request.DetectedLanguage,
            Latency: sw.Elapsed,
            ProviderId: _providerId,
            AppliedLlmRewrite: true);
    }
}
