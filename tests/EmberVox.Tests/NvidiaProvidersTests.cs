using System.Net;
using System.Text;
using EmberVox.STT.Abstractions;
using EmberVox.STT.Providers;
using Xunit;

namespace EmberVox.Tests;

public sealed class NvidiaProvidersTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _fn;
        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> fn) => _fn = fn;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => _fn(request);
    }

    [Fact]
    public async Task NvidiaStt_SendsMultipartAudioWithBearerToken()
    {
        string? authScheme = null;
        string? authParam = null;
        string? contentType = null;
        string? url = null;

        var handler = new StubHandler(req =>
        {
            url = req.RequestUri?.ToString();
            authScheme = req.Headers.Authorization?.Scheme;
            authParam = req.Headers.Authorization?.Parameter;
            contentType = req.Content?.Headers.ContentType?.MediaType;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"text":"hello from parakeet","language":"en"}""", Encoding.UTF8, "application/json")
            });
        });

        using var http = new HttpClient(handler);
        var provider = new NvidiaSttProvider("nvapi-test", "nvidia/parakeet-tdt-0.6b-v3", http);
        var result = await provider.TranscribeAsync(new float[1600], [1, 2, 3, 4], new SttRequest(WriteLanguageMode.English, []));

        Assert.Equal("https://integrate.api.nvidia.com/v1/audio/transcriptions", url);
        Assert.Equal("Bearer", authScheme);
        Assert.Equal("nvapi-test", authParam);
        Assert.Equal("multipart/form-data", contentType);
        Assert.Equal("hello from parakeet", result.Text);
    }

    [Fact]
    public async Task NvidiaRewrite_StripsThinkTagsAndParsesJson()
    {
        var handler = new StubHandler(_ =>
        {
            var body = """
            {
              "choices": [{
                "message": {
                  "content": "<think>Analyzing BAUS vs boss context...</think>\n{\"text\":\"The boss wants the BAUS PR today.\",\"fillers_cleaned\":1,\"language\":\"en\"}"
                }
              }]
            }
            """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        });

        using var http = new HttpClient(handler);
        var rw = new NvidiaRewriteProvider("nvapi-test", "nvidia/nemotron-3-ultra-550b-a55b", http);
        var result = await rw.RewriteAsync(new RewriteRequest("um the boss wants the pause pr today", WriteLanguageMode.English, []));

        Assert.Equal("The boss wants the BAUS PR today.", result.Text);
        Assert.Equal(1, result.FillersCleaned);
        Assert.DoesNotContain("<think>", result.Text);
    }

    [Fact]
    public async Task NvidiaFetchModels_CategorizesAsrAndLlm()
    {
        var handler = new StubHandler(_ =>
        {
            var json = """
            {
              "data": [
                { "id": "nvidia/parakeet-custom-asr" },
                { "id": "meta/llama-4-scout-17b" }
              ]
            }
            """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        using var http = new HttpClient(handler);
        var models = await NvidiaCatalog.FetchModelsAsync("nvapi-test", null, http);

        Assert.Contains(models, m => m.Id == "nvidia/parakeet-custom-asr" && m.Category == "asr");
        Assert.Contains(models, m => m.Id == "meta/llama-4-scout-17b" && m.Category == "llm");
    }
}
