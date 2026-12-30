namespace EmberVox.Core;

public enum PillVisualMode
{
    Hidden,
    WarmingUp,
    Speaking,
    PausedDropout,
    Processing,
    DoneFlash,
    NothingHeard,
    Discarded
}

/// <summary>
/// Pixel-exact layout constants &amp; state transition rules for the 36px Floating Dictation Pill
/// matching the zoomed 1080p reference sheets (pill_exact_states_sheet.png).
/// </summary>
public static class PillMetrics
{
    public const double CapsuleHeight = 36.0;
    public const double CapsuleCornerRadius = 18.0;
    public const double BottomMargin = 20.0;

    public const double CompactWidth = 172.0;
    public const double ExpandedTimerWidth = 218.0;
    public const double ProcessingWidth = 166.0;

    public const double DoneMiniWidth = 48.0;
    public const double DoneMiniHeight = 34.0;
    public const double DoneMiniCornerRadius = 17.0;
    public const int DoneMorphDurationMs = 360;

    public const double NothingHeardWidth = 144.0;
    public const int NothingHeardDurationMs = 1350;

    public const double DiscardedWidth = 106.0;
    public const int DiscardedDurationMs = 1100;

    public const double DotSilentSize = 7.5;
    public const double DotLoudSize = 9.5;

    public const double TimerRevealThresholdSeconds = 5.0;
    public const double SilenceAmplitudeFloor = 0.03;

    public static bool ShouldShowTimer(PillVisualMode mode, TimeSpan elapsed) =>
        mode == PillVisualMode.Speaking && elapsed.TotalSeconds >= TimerRevealThresholdSeconds;

    public static double TargetWidth(PillVisualMode mode, TimeSpan elapsed) => mode switch
    {
        PillVisualMode.DoneFlash => DoneMiniWidth,
        PillVisualMode.NothingHeard => NothingHeardWidth,
        PillVisualMode.Discarded => DiscardedWidth,
        PillVisualMode.Processing => ProcessingWidth,
        PillVisualMode.Speaking when ShouldShowTimer(mode, elapsed) => ExpandedTimerWidth,
        _ => CompactWidth
    };

    public static double TargetHeight(PillVisualMode mode) =>
        mode == PillVisualMode.DoneFlash ? DoneMiniHeight : CapsuleHeight;

    public static double DotSizeForAmplitude(double normalizedAmplitude) =>
        DotSilentSize + (DotLoudSize - DotSilentSize) * Math.Clamp(normalizedAmplitude, 0.0, 1.0);

    public static string FormatElapsed(TimeSpan elapsed)
    {
        var totalSeconds = Math.Max(0, (int)Math.Floor(elapsed.TotalSeconds));
        var mins = totalSeconds / 60;
        var secs = totalSeconds % 60;
        return $"{mins}:{secs:00}";
    }

    public static PillVisualMode FromFsmState(BluetoothWarmupState state, bool triggerDoneFlash = false) => state switch
    {
        BluetoothWarmupState.WarmingUp => PillVisualMode.WarmingUp,
        BluetoothWarmupState.Speaking => PillVisualMode.Speaking,
        BluetoothWarmupState.PausedDropout => PillVisualMode.PausedDropout,
        BluetoothWarmupState.Finalizing => PillVisualMode.Processing,
        _ when triggerDoneFlash => PillVisualMode.DoneFlash,
        _ => PillVisualMode.Hidden
    };

    /// <summary>
    /// Maps raw microphone RMS into a damped waveform amplitude where silence drops to a calm flat line (0.0).
    /// </summary>
    public static double ComputeTargetWaveAmplitude(double liveRms)
    {
        const double noiseGate = 0.0085;
        if (liveRms <= noiseGate)
            return 0.0;

        var normalized = (liveRms - noiseGate) / 0.135;
        return Math.Clamp(normalized, 0.0, 1.0);
    }
}
