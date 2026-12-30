using System.Net;
using System.Text;
using System.Text.Json;
using EmberVox.STT.Abstractions;
using EmberVox.STT.Providers;
using Xunit;

namespace EmberVox.Tests;

public sealed class GeminiProvidersTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _fn;
        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> fn) => _fn = fn;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => _fn(request);
    }

    [Fact]
    public async Task GeminiStt_SendsInlineWavBase64AndHeaderKey_ParsesSinglePassJson()
    {
        string? capturedUrl = null;
        string? capturedHeaderKey = null;
        string? capturedBody = null;

        var handler = new StubHandler(async req =>
        {
            capturedUrl = req.RequestUri?.ToString();
            capturedHeaderKey = req.Headers.TryGetValues("x-goog-api-key", out var vals) ? vals.FirstOrDefault() : null;
            capturedBody = await req.Content!.ReadAsStringAsync();

            var responseJson = """
            {
              "candidates": [{
                "content": {
                  "parts": [{
                    "text": "{\"text\":\"Let's review the BAUS PR first.\",\"fillers_cleaned\":2,\"language\":\"en\"}"
                  }]
                }
              }]
            }
            """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        var provider = new GeminiSttProvider("test-gemini-key", "models/gemini-2.5-flash", singlePassRewrite: true, httpClient: http);
        var fakeWav = new byte[] { 82, 73, 70, 70, 1, 2, 3, 4 };

        var result = await provider.TranscribeAsync(
            new float[1600],
            fakeWav,
            new SttRequest(WriteLanguageMode.English, [new VocabEntry("1", "BAUS", [new("boss")], "Our repo")]));

        Assert.Equal("test-gemini-key", capturedHeaderKey);
        Assert.DoesNotContain("test-gemini-key", capturedUrl);
        Assert.Contains("/models/gemini-2.5-flash:generateContent", capturedUrl);

        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody);
        var inlineData = doc.RootElement.GetProperty("contents")[0].GetProperty("parts")[1].GetProperty("inlineData");
        Assert.Equal("audio/wav", inlineData.GetProperty("mimeType").GetString());
        Assert.Equal(Convert.ToBase64String(fakeWav), inlineData.GetProperty("data").GetString());

        Assert.Equal("Let's review the BAUS PR first.", result.Text);
        Assert.True(result.SinglePassHandledRewrite);
        Assert.Equal(2, result.FillersCleaned);
    }

    [Fact]
    public async Task FetchModelsAsync_FiltersGenerateContentAndStripsPrefix()
    {
        var handler = new StubHandler(req =>
        {
            Assert.Equal("key-123", req.Headers.GetValues("x-goog-api-key").Single());
            var json = """
            {
              "models": [
                {
                  "name": "models/gemini-3.0-flash",
                  "displayName": "Gemini 3.0 Flash",
                  "supportedGenerationMethods": ["generateContent", "countTokens"]
                },
                {
                  "name": "models/text-embedding-004",
                  "displayName": "Embedding",
                  "supportedGenerationMethods": ["embedContent"]
                }
              ]
            }
            """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        using var http = new HttpClient(handler);
        var models = await GeminiCatalog.FetchModelsAsync("key-123", http);

        Assert.Contains(models, m => m.Id == "gemini-3.1-flash-lite");
        Assert.Contains(models, m => m.Id == "gemini-3.0-flash");
        Assert.DoesNotContain(models, m => m.Id == "text-embedding-004");
        Assert.DoesNotContain(models, m => m.Id.StartsWith("models/"));
    }
}
