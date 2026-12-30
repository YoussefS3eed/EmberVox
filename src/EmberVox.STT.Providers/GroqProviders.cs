using EmberVox.STT.Abstractions;

namespace EmberVox.STT.Providers;

public static class GroqProviders
{
    public const string GroqBaseUrl = "https://api.groq.com/openai/v1";
    public const string DefaultWhisperModel = "whisper-large-v3-turbo";
    public const string DefaultRewriteModel = "llama-3.3-70b-versatile";

    public static ISttProvider CreateStt(string apiKey, string? model = null, HttpClient? httpClient = null) =>
        new OpenAiCompatibleSttProvider(
            baseUrl: GroqBaseUrl,
            apiKey: apiKey,
            model: string.IsNullOrWhiteSpace(model) ? DefaultWhisperModel : model,
            providerId: "groq-whisper",
            displayName: "Groq Whisper Large-v3-Turbo",
            httpClient: httpClient);

    public static ITextRewriteProvider CreateRewrite(string apiKey, string? model = null, HttpClient? httpClient = null) =>
        new OpenAiCompatibleRewriteProvider(
            baseUrl: GroqBaseUrl,
            apiKey: apiKey,
            model: string.IsNullOrWhiteSpace(model) ? DefaultRewriteModel : model,
            providerId: "groq-llama",
            displayName: "Groq Llama Rewrite",
            httpClient: httpClient);
}
