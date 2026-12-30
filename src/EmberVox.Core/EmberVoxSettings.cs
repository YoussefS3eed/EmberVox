using EmberVox.Platform.Abstractions;
using EmberVox.STT.Abstractions;

namespace EmberVox.Core;

public static class ApiKeySecretNames
{
    public const string Gemini = "apikey:gemini";
    public const string Nvidia = "apikey:nvidia";
    public const string Groq = "apikey:groq";
    public const string OpenAi = "apikey:openai";
    public const string Deepgram = "apikey:deepgram";
    public const string Custom = "apikey:custom";

    public static string ForCloudProvider(CloudSttProviderKind kind) => kind switch
    {
        CloudSttProviderKind.Gemini => Gemini,
        CloudSttProviderKind.Nvidia => Nvidia,
        CloudSttProviderKind.Groq => Groq,
        CloudSttProviderKind.OpenAi => OpenAi,
        CloudSttProviderKind.Deepgram => Deepgram,
        CloudSttProviderKind.CustomOpenAiCompatible => Custom,
        _ => Custom
    };

    public static string ForRewriteProvider(RewriteProviderKind kind) => kind switch
    {
        RewriteProviderKind.Gemini => Gemini,
        RewriteProviderKind.Nvidia => Nvidia,
        RewriteProviderKind.GroqLlama => Groq,
        RewriteProviderKind.OpenAi => OpenAi,
        _ => Custom
    };
}

public sealed class EmberVoxSettings
{
    public ExecutionMode ExecutionMode { get; set; } = ExecutionMode.HybridAuto;
    public WriteLanguageMode WriteMode { get; set; } = WriteLanguageMode.English;
    public CloudSttProviderKind CloudProvider { get; set; } = CloudSttProviderKind.Gemini;
    public RewriteProviderKind RewriteProvider { get; set; } = RewriteProviderKind.SinglePassSkipStage2;

    // Selected model IDs per provider
    public string OfflineModelId { get; set; } = "small";
    public string GeminiSttModel { get; set; } = "gemini-3.1-flash-lite";
    public string GeminiRewriteModel { get; set; } = "gemini-3.1-flash-lite";
    public string NvidiaSttModel { get; set; } = "nvidia/nemotron-3-nano-omni-30b-a3b-reasoning";
    public string NvidiaRewriteModel { get; set; } = "nvidia/nemotron-3-ultra-550b-a55b";
    public string GroqSttModel { get; set; } = "whisper-large-v3-turbo";
    public string GroqRewriteModel { get; set; } = "llama-3.3-70b-versatile";
    public string OpenAiSttModel { get; set; } = "whisper-1";
    public string OpenAiRewriteModel { get; set; } = "gpt-4o-mini";
    public string DeepgramSttModel { get; set; } = "nova-3";
    public string CustomBaseUrl { get; set; } = "https://api.openai.com/v1";
    public string CustomSttModel { get; set; } = "whisper-1";
    public string CustomRewriteModel { get; set; } = "gpt-4o-mini";
    public string OllamaBaseUrl { get; set; } = "http://localhost:11434/v1";
    public string OllamaModel { get; set; } = "llama3.2";

    public string? SelectedMicDeviceId { get; set; }
    public int RecordingsKeptDays { get; set; } = 30;
    public int BaselineWpm { get; set; } = 40;
    public string ThemeId { get; set; } = "ocean-dark";
    public bool LaunchAtLogin { get; set; }
    public bool AlwaysRunAsAdmin { get; set; }
    public bool HideBtTipOnHome { get; set; }
    public bool HideRecentTip { get; set; }

    // Dynamic customizable shortcuts
    public int[] DictationShortcutVks { get; set; } = [HotkeyBinding.VkControl, HotkeyBinding.VkLWin];
    public bool DictationShortcutAnySide { get; set; } = true;
    public int[]? WriteModeShortcutVks { get; set; }
    public bool WriteModeShortcutAnySide { get; set; } = true;

    public HotkeyBinding GetDictationBinding()
    {
        if (DictationShortcutVks is { Length: > 0 })
        {
            var b = new HotkeyBinding(DictationShortcutVks, DictationShortcutAnySide);
            if (b.IsValid()) return b;
        }
        return HotkeyBinding.DefaultDictation();
    }

    public void SetDictationBinding(HotkeyBinding binding)
    {
        DictationShortcutVks = binding.VkCodes.ToArray();
        DictationShortcutAnySide = binding.AnySideModifiers;
    }

    public HotkeyBinding? GetWriteModeBinding()
    {
        if (WriteModeShortcutVks is { Length: > 0 })
        {
            var b = new HotkeyBinding(WriteModeShortcutVks, WriteModeShortcutAnySide);
            if (b.IsValid()) return b;
        }
        return null;
    }

    public void SetWriteModeBinding(HotkeyBinding? binding)
    {
        WriteModeShortcutVks = binding?.VkCodes.ToArray();
        WriteModeShortcutAnySide = binding?.AnySideModifiers ?? true;
    }
}
