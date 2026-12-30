using EmberVox.STT.Abstractions;

namespace EmberVox.Core;

public sealed record EnginePresetDefinition(
    string Id,
    string Label,
    string ToastSummary,
    ExecutionMode ExecutionMode,
    CloudSttProviderKind CloudProvider,
    RewriteProviderKind RewriteProvider,
    string? GeminiModel = null,
    string? NvidiaSttModel = null,
    string? NvidiaRewriteModel = null,
    string OfflineModelId = "small");

/// <summary>
/// Smart one-click engine presets tuned from live end-to-end benchmarks across
/// Google Gemini, NVIDIA NIM, and local whisper.cpp.
/// </summary>
public static class EnginePresetCatalog
{
    public const string DefaultGeminiModel = "gemini-3.1-flash-lite";
    public const string DefaultNvidiaSttModel = "nvidia/nemotron-3-nano-omni-30b-a3b-reasoning";
    public const string DefaultNvidiaRewriteModel = "nvidia/nemotron-3-ultra-550b-a55b";
    public const string DefaultOfflineModel = "small";

    public static IReadOnlyList<EnginePresetDefinition> All { get; } =
    [
        new(
            Id: "gemini-direct",
            Label: "Best Speed & Quality (Gemini)",
            ToastSummary: "Preset active: Best Speed & Quality (Gemini 3.1 Flash Lite single-pass + small offline fallback)",
            ExecutionMode: ExecutionMode.HybridAuto,
            CloudProvider: CloudSttProviderKind.Gemini,
            RewriteProvider: RewriteProviderKind.SinglePassSkipStage2,
            GeminiModel: DefaultGeminiModel,
            OfflineModelId: DefaultOfflineModel),

        new(
            Id: "nvidia-hybrid",
            Label: "NVIDIA NIM (Nemotron Ultra)",
            ToastSummary: "Preset active: NVIDIA NIM (Nemotron Omni + Nemotron Ultra 550B + small offline fallback)",
            ExecutionMode: ExecutionMode.HybridAuto,
            CloudProvider: CloudSttProviderKind.Nvidia,
            RewriteProvider: RewriteProviderKind.Nvidia,
            NvidiaSttModel: DefaultNvidiaSttModel,
            NvidiaRewriteModel: DefaultNvidiaRewriteModel,
            OfflineModelId: DefaultOfflineModel),

        new(
            Id: "offline-gemini",
            Label: "Offline Whisper + Gemini Rewrite",
            ToastSummary: "Preset active: Offline whisper.cpp small + fast Gemini 3.1 Flash Lite rewrite",
            ExecutionMode: ExecutionMode.HybridAuto,
            CloudProvider: CloudSttProviderKind.LocalWhisper,
            RewriteProvider: RewriteProviderKind.Gemini,
            GeminiModel: DefaultGeminiModel,
            OfflineModelId: DefaultOfflineModel),

        new(
            Id: "offline-nvidia",
            Label: "Offline Whisper + NVIDIA Rewrite",
            ToastSummary: "Preset active: Offline whisper.cpp small + NVIDIA Nemotron Ultra 550B rewrite",
            ExecutionMode: ExecutionMode.HybridAuto,
            CloudProvider: CloudSttProviderKind.LocalWhisper,
            RewriteProvider: RewriteProviderKind.Nvidia,
            NvidiaRewriteModel: DefaultNvidiaRewriteModel,
            OfflineModelId: DefaultOfflineModel),

        new(
            Id: "offline-only",
            Label: "100% Offline (Local whisper.cpp)",
            ToastSummary: "Preset active: 100% Offline (local whisper.cpp small, zero cloud calls)",
            ExecutionMode: ExecutionMode.OfflineOnly,
            CloudProvider: CloudSttProviderKind.LocalWhisper,
            RewriteProvider: RewriteProviderKind.Off,
            OfflineModelId: DefaultOfflineModel)
    ];

    public static EnginePresetDefinition? Find(string? id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public static void ApplyTo(EmberVoxSettings settings, EnginePresetDefinition preset)
    {
        settings.ExecutionMode = preset.ExecutionMode;
        settings.CloudProvider = preset.CloudProvider;
        settings.RewriteProvider = preset.RewriteProvider;
        settings.OfflineModelId = preset.OfflineModelId;

        if (!string.IsNullOrWhiteSpace(preset.GeminiModel))
        {
            settings.GeminiSttModel = preset.GeminiModel;
            settings.GeminiRewriteModel = preset.GeminiModel;
        }
        if (!string.IsNullOrWhiteSpace(preset.NvidiaSttModel))
            settings.NvidiaSttModel = preset.NvidiaSttModel;
        if (!string.IsNullOrWhiteSpace(preset.NvidiaRewriteModel))
            settings.NvidiaRewriteModel = preset.NvidiaRewriteModel;
    }

    public static string? GetActivePresetId(EmberVoxSettings s)
    {
        foreach (var p in All)
        {
            if (s.ExecutionMode != p.ExecutionMode ||
                s.CloudProvider != p.CloudProvider ||
                s.RewriteProvider != p.RewriteProvider)
                continue;

            if (p.GeminiModel is not null &&
                p.CloudProvider == CloudSttProviderKind.Gemini &&
                !string.Equals(s.GeminiSttModel, p.GeminiModel, StringComparison.OrdinalIgnoreCase))
                continue;

            if (p.GeminiModel is not null &&
                p.RewriteProvider == RewriteProviderKind.Gemini &&
                !string.Equals(s.GeminiRewriteModel, p.GeminiModel, StringComparison.OrdinalIgnoreCase))
                continue;

            if (p.NvidiaSttModel is not null &&
                !string.Equals(s.NvidiaSttModel, p.NvidiaSttModel, StringComparison.OrdinalIgnoreCase))
                continue;

            if (p.NvidiaRewriteModel is not null &&
                !string.Equals(s.NvidiaRewriteModel, p.NvidiaRewriteModel, StringComparison.OrdinalIgnoreCase))
                continue;

            return p.Id;
        }
        return null;
    }
}
