using EmberVox.Core;
using EmberVox.STT.Abstractions;
using Xunit;

namespace EmberVox.Tests;

public class EnginePresetCatalogTests
{
    [Fact]
    public void AllFivePresets_ConfigureCompleteSettingsAndRoundTripActiveId()
    {
        Assert.Equal(5, EnginePresetCatalog.All.Count);

        var settings = new EmberVoxSettings();
        foreach (var preset in EnginePresetCatalog.All)
        {
            EnginePresetCatalog.ApplyTo(settings, preset);
            Assert.Equal(preset.ExecutionMode, settings.ExecutionMode);
            Assert.Equal(preset.CloudProvider, settings.CloudProvider);
            Assert.Equal(preset.RewriteProvider, settings.RewriteProvider);
            Assert.Equal(preset.OfflineModelId, settings.OfflineModelId);
            Assert.Equal(preset.Id, EnginePresetCatalog.GetActivePresetId(settings));
        }
    }

    [Fact]
    public void DefaultPreset_IsBestSpeedAndQualityGemini31FlashLite()
    {
        var settings = new EmberVoxSettings();
        Assert.Equal("gemini-direct", EnginePresetCatalog.GetActivePresetId(settings));
        Assert.Equal("gemini-3.1-flash-lite", settings.GeminiSttModel);
        Assert.Equal(RewriteProviderKind.SinglePassSkipStage2, settings.RewriteProvider);
        Assert.Equal("small", settings.OfflineModelId);
    }
}
