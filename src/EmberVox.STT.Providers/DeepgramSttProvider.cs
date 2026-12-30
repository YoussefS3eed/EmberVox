using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using EmberVox.STT.Abstractions;

namespace EmberVox.STT.Providers;

public sealed class DeepgramSttProvider : ISttProvider
{
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly string _model;

    public DeepgramSttProvider(string apiKey, string model = "nova-3", HttpClient? httpClient = null)
    {
        _apiKey = apiKey;
        _model = string.IsNullOrWhiteSpace(model) ? "nova-3" : model;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
    }

    public string ProviderId => "deepgram-nova3";
    public string DisplayName => "Deepgram Nova-3";
    public bool IsOfflineLocal => false;

    public async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
            return new ProviderHealthStatus(false, "Deepgram API key is missing.");

        var sw = Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.deepgram.com/v1/projects");
            req.Headers.Authorization = new AuthenticationHeaderValue("Token", _apiKey);
            using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
            sw.Stop();
            return resp.IsSuccessStatusCode
                ? new ProviderHealthStatus(true, $"Deepgram connected ({sw.ElapsedMilliseconds} ms)", sw.Elapsed)
                : new ProviderHealthStatus(false, $"Deepgram HTTP {(int)resp.StatusCode}", sw.Elapsed);
        }
        catch (Exception ex)
        {
            return new ProviderHealthStatus(false, $"Deepgram unreachable: {ex.Message}");
        }
    }

    public async Task<SttResult> TranscribeAsync(
        ReadOnlyMemory<float> mono16kSamples,
        byte[] wav16kPcm16Bytes,
        SttRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
            throw new InvalidOperationException("Deepgram API key is not configured.");

        var sw = Stopwatch.StartNew();
        var query = new List<string>
        {
            $"model={Uri.EscapeDataString(_model)}",
            "smart_format=true",
            "detect_language=true"
        };

        foreach (var term in request.Vocabulary.Where(v => v.IsEnabled && !string.IsNullOrWhiteSpace(v.ShouldBe)).Take(25))
        {
            query.Add($"keyterm={Uri.EscapeDataString(term.ShouldBe.Trim())}");
        }

        var url = $"https://api.deepgram.com/v1/listen?{string.Join("&", query)}";
        using var httpReq = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new ByteArrayContent(wav16kPcm16Bytes)
        };
        httpReq.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        httpReq.Headers.Authorization = new AuthenticationHeaderValue("Token", _apiKey);

        using var resp = await _httpClient.SendAsync(httpReq, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Deepgram STT failed ({(int)resp.StatusCode})");

        string text = string.Empty;
        string? detectedLang = null;
        double? confidence = null;

        using (var doc = JsonDocument.Parse(body))
        {
            if (doc.RootElement.TryGetProperty("results", out var results) &&
                results.TryGetProperty("channels", out var channels) &&
                channels.GetArrayLength() > 0)
            {
                var ch = channels[0];
                if (ch.TryGetProperty("detected_language", out var dl))
                    detectedLang = dl.GetString();

                if (ch.TryGetProperty("alternatives", out var alts) && alts.GetArrayLength() > 0)
                {
                    var alt = alts[0];
                    if (alt.TryGetProperty("transcript", out var tr))
                        text = tr.GetString() ?? string.Empty;
                    if (alt.TryGetProperty("confidence", out var cf))
                        confidence = cf.GetDouble();
                }
            }
        }

        sw.Stop();
        return new SttResult(
            Text: text.Trim(),
            DetectedLanguage: detectedLang,
            Confidence: confidence,
            Latency: sw.Elapsed,
            ProviderId: ProviderId,
            UsedOfflineFallback: false);
    }
}
