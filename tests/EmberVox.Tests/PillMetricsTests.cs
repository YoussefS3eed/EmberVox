using EmberVox.Core;
using Xunit;

namespace EmberVox.Tests;

public class PillMetricsTests
{
    [Fact]
    public void TimerAndWidthExpansion_TriggersAtFiveSeconds()
    {
        Assert.False(PillMetrics.ShouldShowTimer(PillVisualMode.Speaking, TimeSpan.FromSeconds(4.9)));
        Assert.Equal(172.0, PillMetrics.TargetWidth(PillVisualMode.Speaking, TimeSpan.FromSeconds(4.9)));

        Assert.True(PillMetrics.ShouldShowTimer(PillVisualMode.Speaking, TimeSpan.FromSeconds(5.0)));
        Assert.Equal(218.0, PillMetrics.TargetWidth(PillVisualMode.Speaking, TimeSpan.FromSeconds(5.0)));
        Assert.Equal("0:05", PillMetrics.FormatElapsed(TimeSpan.FromSeconds(5.0)));
        Assert.Equal("0:12", PillMetrics.FormatElapsed(TimeSpan.FromSeconds(12.9)));
        Assert.Equal("1:04", PillMetrics.FormatElapsed(TimeSpan.FromSeconds(64.2)));
    }

    [Fact]
    public void ProcessingDoneNothingHeardAndDiscarded_UseExactVideoDimensions()
    {
        Assert.False(PillMetrics.ShouldShowTimer(PillVisualMode.Processing, TimeSpan.FromSeconds(12)));
        Assert.Equal(166.0, PillMetrics.TargetWidth(PillVisualMode.Processing, TimeSpan.FromSeconds(12)));
        Assert.Equal(36.0, PillMetrics.CapsuleHeight);

        Assert.Equal(48.0, PillMetrics.TargetWidth(PillVisualMode.DoneFlash, TimeSpan.Zero));
        Assert.Equal(34.0, PillMetrics.TargetHeight(PillVisualMode.DoneFlash));
        Assert.Equal(360, PillMetrics.DoneMorphDurationMs);

        Assert.Equal(144.0, PillMetrics.TargetWidth(PillVisualMode.NothingHeard, TimeSpan.Zero));
        Assert.Equal(36.0, PillMetrics.TargetHeight(PillVisualMode.NothingHeard));
        Assert.Equal(1350, PillMetrics.NothingHeardDurationMs);

        Assert.Equal(106.0, PillMetrics.TargetWidth(PillVisualMode.Discarded, TimeSpan.Zero));
        Assert.Equal(36.0, PillMetrics.TargetHeight(PillVisualMode.Discarded));
        Assert.Equal(1100, PillMetrics.DiscardedDurationMs);
    }

    [Fact]
    public void DotSize_ScalesSmoothlyFromSilentToLoud()
    {
        Assert.Equal(7.5, PillMetrics.DotSizeForAmplitude(0.0));
        Assert.Equal(8.5, PillMetrics.DotSizeForAmplitude(0.5));
        Assert.Equal(9.5, PillMetrics.DotSizeForAmplitude(1.0));
    }

    [Fact]
    public void WaveAmplitude_IsFlatZeroInSilence_AndScalesOnSpeech()
    {
        Assert.Equal(0.0, PillMetrics.ComputeTargetWaveAmplitude(0.0));
        Assert.Equal(0.0, PillMetrics.ComputeTargetWaveAmplitude(0.005));
        Assert.Equal(0.0, PillMetrics.ComputeTargetWaveAmplitude(0.0085));

        var soft = PillMetrics.ComputeTargetWaveAmplitude(0.04);
        var loud = PillMetrics.ComputeTargetWaveAmplitude(0.18);
        Assert.InRange(soft, 0.15, 0.35);
        Assert.Equal(1.0, loud);
    }

    [Fact]
    public void FromFsmState_MapsDoneFlashOnlyWhenRequested()
    {
        Assert.Equal(PillVisualMode.WarmingUp, PillMetrics.FromFsmState(BluetoothWarmupState.WarmingUp));
        Assert.Equal(PillVisualMode.Speaking, PillMetrics.FromFsmState(BluetoothWarmupState.Speaking));
        Assert.Equal(PillVisualMode.PausedDropout, PillMetrics.FromFsmState(BluetoothWarmupState.PausedDropout));
        Assert.Equal(PillVisualMode.Processing, PillMetrics.FromFsmState(BluetoothWarmupState.Finalizing));
        Assert.Equal(PillVisualMode.Hidden, PillMetrics.FromFsmState(BluetoothWarmupState.Idle, triggerDoneFlash: false));
        Assert.Equal(PillVisualMode.DoneFlash, PillMetrics.FromFsmState(BluetoothWarmupState.Idle, triggerDoneFlash: true));
        Assert.Equal(PillVisualMode.DoneFlash, PillMetrics.FromFsmState(BluetoothWarmupState.StayingReady, triggerDoneFlash: true));
    }
}
