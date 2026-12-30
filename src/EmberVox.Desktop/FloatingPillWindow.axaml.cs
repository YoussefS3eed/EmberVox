using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using EmberVox.Core;
using EmberVox.Platform.Abstractions;
using EmberVox.STT.Abstractions;

namespace EmberVox.Desktop;

public partial class FloatingPillWindow : Window
{
    private readonly IOverlayWindowAdapter _overlayAdapter;
    private readonly DispatcherTimer _hideAfterFadeTimer;
    private readonly DispatcherTimer _doneFlashTimer;
    private readonly DispatcherTimer _nothingHeardTimer;
    private readonly DispatcherTimer _discardedTimer;

    private double _pulseTick;
    private BluetoothWarmupState _lastState = BluetoothWarmupState.Idle;
    private PillVisualMode _visualMode = PillVisualMode.Hidden;
    private WriteLanguageMode _writeMode = WriteLanguageMode.English;
    private DateTimeOffset? _speakingStartUtc;
    private bool _transientFlashActive;
    private bool _sessionTimerArmed;
    private bool _nativeMaterialized;
    private double _smoothAmp;
    private int _ringSampleCounter;

    public FloatingPillWindow(IOverlayWindowAdapter overlayAdapter)
    {
        _overlayAdapter = overlayAdapter;
        InitializeComponent();

        _hideAfterFadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _hideAfterFadeTimer.Tick += (_, _) =>
        {
            _hideAfterFadeTimer.Stop();
            if (_visualMode == PillVisualMode.Hidden)
                HideOverlaySafely();
        };

        _doneFlashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PillMetrics.DoneMorphDurationMs) };
        _doneFlashTimer.Tick += (_, _) => FadeOutTransient();

        _nothingHeardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PillMetrics.NothingHeardDurationMs) };
        _nothingHeardTimer.Tick += (_, _) => FadeOutTransient();

        _discardedTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PillMetrics.DiscardedDurationMs) };
        _discardedTimer.Tick += (_, _) => FadeOutTransient();

        Opened += (_, _) =>
        {
            _nativeMaterialized = true;
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            _overlayAdapter.ConfigureAsNonActivatingFloatingPill(handle);
            PositionBottomCenterNoActivate();
        };
    }

    public PillVisualMode VisualMode => _visualMode;

    private void FadeOutTransient()
    {
        _doneFlashTimer.Stop();
        _nothingHeardTimer.Stop();
        _discardedTimer.Stop();
        _transientFlashActive = false;
        _visualMode = PillVisualMode.Hidden;
        RootStack.Opacity = 0;
        RootStack.RenderTransform = new TranslateTransform(0, 4);
        _hideAfterFadeTimer.Stop();
        _hideAfterFadeTimer.Start();
    }

    public void SetWriteMode(WriteLanguageMode mode)
    {
        _writeMode = mode;
        LangBadgeText.Text = mode == WriteLanguageMode.AsSpoken ? "AR" : "EN";
    }

    public void RefreshTheme()
    {
        var palette = ThemeManager.Current;
        var accent = Color.Parse(palette.AccentPrimary);
        DoneBar.Background = new SolidColorBrush(accent);
        DoneBar.BoxShadow = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 10, Color = Color.FromArgb(0x88, accent.R, accent.G, accent.B) });
        ProcessingGlider.Background = new SolidColorBrush(accent);
        LiveWave.InvalidateVisual();

        if (_visualMode != PillVisualMode.Hidden && !_transientFlashActive)
        {
            SetState(_lastState, ToastBorder.IsVisible ? ToastText.Text : null);
        }
    }

    private (int X, int Y, int W, int H) ComputeBottomCenterPixels()
    {
        var screen = Screens.Primary;
        if (screen is null)
            return (0, 0, (int)Width, (int)Height);

        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var logicalWidth = area.Width / scale;
        var logicalHeight = area.Height / scale;
        var originX = area.X / scale;
        var originY = area.Y / scale;

        var x = originX + (logicalWidth - Width) / 2.0;
        var y = originY + logicalHeight - Height - PillMetrics.BottomMargin;
        return ((int)(x * scale), (int)(y * scale), (int)(Width * scale), (int)(Height * scale));
    }

    public void PositionBottomCenterNoActivate()
    {
        var (px, py, _, _) = ComputeBottomCenterPixels();
        Position = new PixelPoint(px, py);
    }

    private void ShowOverlayNoActivate()
    {
        var (px, py, pw, ph) = ComputeBottomCenterPixels();
        if (!_nativeMaterialized)
        {
            Position = new PixelPoint(px, py);
            Show();
            _nativeMaterialized = true;
            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            _overlayAdapter.ShowNonActivating(handle, px, py, pw, ph);
            return;
        }

        var existingHandle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (existingHandle != 0)
            _overlayAdapter.ShowNonActivating(existingHandle, px, py, pw, ph);
    }

    private void HideOverlaySafely()
    {
        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle != 0)
            _overlayAdapter.HideOverlay(handle);
        else
            Hide();
    }

    private void StopAllTransientTimers()
    {
        _doneFlashTimer.Stop();
        _nothingHeardTimer.Stop();
        _discardedTimer.Stop();
        _hideAfterFadeTimer.Stop();
    }

    public void TriggerDoneFlash()
    {
        StopAllTransientTimers();

        var palette = ThemeManager.Current;
        var accent = Color.Parse(palette.AccentPrimary);

        _lastState = BluetoothWarmupState.Idle;
        _visualMode = PillVisualMode.DoneFlash;
        _transientFlashActive = true;
        _speakingStartUtc = null;
        _sessionTimerArmed = false;

        ShowOverlayNoActivate();
        RootStack.Opacity = 1;
        RootStack.RenderTransform = new TranslateTransform(0, 0);
        ToastBorder.IsVisible = false;
        NothingHeardPanel.IsVisible = false;
        DiscardedText.IsVisible = false;
        NormalContentGrid.Opacity = 0;
        NormalContentGrid.IsVisible = false;
        DoneBar.IsVisible = true;
        DoneBar.Background = new SolidColorBrush(accent);
        DoneBar.BoxShadow = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 10, Color = Color.FromArgb(0x99, accent.R, accent.G, accent.B) });

        PillContainer.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, accent.R, accent.G, accent.B));
        PillContainer.BoxShadow = new BoxShadows(
            new BoxShadow { OffsetX = 0, OffsetY = 8, Blur = 22, Color = Color.Parse("#AA000000") },
            [new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 14, Color = Color.FromArgb(0x36, accent.R, accent.G, accent.B) }]);
        PillContainer.Width = PillMetrics.DoneMiniWidth;
        PillContainer.Height = PillMetrics.DoneMiniHeight;
        PillContainer.CornerRadius = new CornerRadius(PillMetrics.DoneMiniCornerRadius);

        _doneFlashTimer.Start();
    }

    public void TriggerNothingHeard()
    {
        StopAllTransientTimers();

        var palette = ThemeManager.Current;
        _lastState = BluetoothWarmupState.Idle;
        _visualMode = PillVisualMode.NothingHeard;
        _transientFlashActive = true;
        _speakingStartUtc = null;
        _sessionTimerArmed = false;

        ShowOverlayNoActivate();
        RootStack.Opacity = 1;
        RootStack.RenderTransform = new TranslateTransform(0, 0);
        ToastBorder.IsVisible = false;
        NormalContentGrid.Opacity = 0;
        NormalContentGrid.IsVisible = false;
        DoneBar.IsVisible = false;
        DiscardedText.IsVisible = false;
        NothingHeardPanel.IsVisible = true;

        PillContainer.BorderBrush = new SolidColorBrush(Color.Parse(palette.BorderPill));
        PillContainer.BoxShadow = BoxShadows.Parse("0 8 22 0 #A6000000");
        PillContainer.Width = PillMetrics.NothingHeardWidth;
        PillContainer.Height = PillMetrics.CapsuleHeight;
        PillContainer.CornerRadius = new CornerRadius(PillMetrics.CapsuleCornerRadius);

        _nothingHeardTimer.Start();
    }

    public void TriggerDiscarded()
    {
        StopAllTransientTimers();

        var palette = ThemeManager.Current;
        _lastState = BluetoothWarmupState.Idle;
        _visualMode = PillVisualMode.Discarded;
        _transientFlashActive = true;
        _speakingStartUtc = null;
        _sessionTimerArmed = false;

        ShowOverlayNoActivate();
        RootStack.Opacity = 1;
        RootStack.RenderTransform = new TranslateTransform(0, 0);
        ToastBorder.IsVisible = false;
        NormalContentGrid.Opacity = 0;
        NormalContentGrid.IsVisible = false;
        DoneBar.IsVisible = false;
        NothingHeardPanel.IsVisible = false;
        DiscardedText.IsVisible = true;

        PillContainer.BorderBrush = new SolidColorBrush(Color.Parse(palette.BorderPill));
        PillContainer.BoxShadow = BoxShadows.Parse("0 8 22 0 #A6000000");
        PillContainer.Width = PillMetrics.DiscardedWidth;
        PillContainer.Height = PillMetrics.CapsuleHeight;
        PillContainer.CornerRadius = new CornerRadius(PillMetrics.CapsuleCornerRadius);

        _discardedTimer.Start();
    }

    public void SetState(BluetoothWarmupState state, string? toast = null, bool isError = false, bool flashDone = false, bool nothingHeard = false, bool discarded = false)
    {
        if (state is BluetoothWarmupState.Idle or BluetoothWarmupState.StayingReady)
        {
            if (discarded) { TriggerDiscarded(); return; }
            if (nothingHeard) { TriggerNothingHeard(); return; }
            if (flashDone) { TriggerDoneFlash(); return; }
            if (_transientFlashActive) return;

            _lastState = state;
            _visualMode = PillVisualMode.Hidden;
            _speakingStartUtc = null;
            _sessionTimerArmed = false;
            RootStack.Opacity = 0;
            RootStack.RenderTransform = new TranslateTransform(0, 4);
            _hideAfterFadeTimer.Stop();
            _hideAfterFadeTimer.Start();
            return;
        }

        StopAllTransientTimers();
        _transientFlashActive = false;

        if (state == BluetoothWarmupState.WarmingUp)
        {
            _speakingStartUtc = null;
            _sessionTimerArmed = false;
            LiveWave.ResetEnvelope();
        }
        else if (state == BluetoothWarmupState.Speaking && !_sessionTimerArmed)
        {
            _speakingStartUtc = DateTimeOffset.UtcNow;
            _sessionTimerArmed = true;
            _smoothAmp = 0;
            LiveWave.ResetEnvelope();
        }
        else if (state == BluetoothWarmupState.Finalizing)
        {
            _sessionTimerArmed = false;
        }

        _lastState = state;
        _visualMode = PillMetrics.FromFsmState(state);

        var palette = ThemeManager.Current;
        var accentColor = Color.Parse(palette.AccentPrimary);
        var accentBrush = new SolidColorBrush(accentColor);
        var dashBrush = new SolidColorBrush(Color.Parse(palette.DashColor));

        ShowOverlayNoActivate();
        RootStack.Opacity = 1;
        RootStack.RenderTransform = new TranslateTransform(0, 0);
        DoneBar.IsVisible = false;
        NothingHeardPanel.IsVisible = false;
        DiscardedText.IsVisible = false;
        NormalContentGrid.IsVisible = true;
        NormalContentGrid.Opacity = 1;
        LangBadgeText.Text = _writeMode == WriteLanguageMode.AsSpoken ? "AR" : "EN";

        var showCue = !string.IsNullOrWhiteSpace(toast) &&
                      (isError ||
                       toast.Contains("hear you", StringComparison.OrdinalIgnoreCase) ||
                       toast.Contains("Hands-free", StringComparison.OrdinalIgnoreCase));
        if (showCue)
        {
            ToastBorder.IsVisible = true;
            ToastText.Text = toast!;
            ToastBorder.Background = new SolidColorBrush(Color.Parse(palette.PillToastBg));
            ToastBorder.BorderBrush = new SolidColorBrush(isError ? Color.Parse("#77EF5350") : Color.FromArgb(0x70, accentColor.R, accentColor.G, accentColor.B));
            ToastText.Foreground = new SolidColorBrush(isError ? Color.Parse("#FCA5A5") : Color.Parse(palette.PillToastText));
        }
        else
        {
            ToastBorder.IsVisible = false;
        }

        GlowHalo.IsVisible = false;
        GlowHalo.Fill = new SolidColorBrush(Color.FromArgb(0x45, accentColor.R, accentColor.G, accentColor.B));
        DotHost.IsVisible = true;
        WarmupText.IsVisible = false;
        LiveWave.IsVisible = false;
        LiveWave.IsDashed = false;
        ProcessingTrack.IsVisible = false;
        ProcessingGlider.Background = accentBrush;

        var elapsed = _speakingStartUtc.HasValue ? DateTimeOffset.UtcNow - _speakingStartUtc.Value : TimeSpan.Zero;
        var showTimer = PillMetrics.ShouldShowTimer(_visualMode, elapsed);
        TimerText.IsVisible = showTimer;
        TimerText.Opacity = showTimer ? 1.0 : 0.0;
        if (showTimer)
            TimerText.Text = PillMetrics.FormatElapsed(elapsed);

        PillContainer.Width = PillMetrics.TargetWidth(_visualMode, elapsed);
        PillContainer.Height = PillMetrics.CapsuleHeight;
        PillContainer.CornerRadius = new CornerRadius(PillMetrics.CapsuleCornerRadius);

        switch (state)
        {
            case BluetoothWarmupState.WarmingUp:
                PillContainer.BorderBrush = new SolidColorBrush(Color.Parse(palette.BorderPill));
                PillContainer.BoxShadow = BoxShadows.Parse("0 8 22 0 #A6000000");
                StatusDot.Fill = Brushes.Transparent;
                StatusDot.Stroke = dashBrush;
                StatusDot.StrokeThickness = 1.5;
                StatusDot.Width = 8.0;
                StatusDot.Height = 8.0;
                WarmupText.Text = "Warming up...";
                WarmupText.IsVisible = true;
                break;

            case BluetoothWarmupState.Speaking:
                PillContainer.BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, accentColor.R, accentColor.G, accentColor.B));
                PillContainer.BoxShadow = new BoxShadows(
                    new BoxShadow { OffsetX = 0, OffsetY = 8, Blur = 22, Color = Color.Parse("#A6000000") },
                    [new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 16, Color = Color.FromArgb(0x2E, accentColor.R, accentColor.G, accentColor.B) }]);
                GlowHalo.IsVisible = true;
                StatusDot.Fill = accentBrush;
                StatusDot.Stroke = null;
                StatusDot.Width = PillMetrics.DotSilentSize;
                StatusDot.Height = PillMetrics.DotSilentSize;
                LiveWave.IsDashed = false;
                LiveWave.PureWhiteLine = true;
                LiveWave.IsVisible = true;
                break;

            case BluetoothWarmupState.PausedDropout:
                PillContainer.BorderBrush = new SolidColorBrush(Color.Parse(palette.BorderPill));
                PillContainer.BoxShadow = BoxShadows.Parse("0 8 22 0 #A6000000");
                StatusDot.Fill = Brushes.Transparent;
                StatusDot.Stroke = dashBrush;
                StatusDot.StrokeThickness = 1.5;
                StatusDot.Width = 8.0;
                StatusDot.Height = 8.0;
                LiveWave.IsDashed = true;
                LiveWave.IsVisible = true;
                break;

            case BluetoothWarmupState.Finalizing:
                PillContainer.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, accentColor.R, accentColor.G, accentColor.B));
                PillContainer.BoxShadow = BoxShadows.Parse("0 8 22 0 #A6000000");
                DotHost.IsVisible = false;
                ProcessingTrack.IsVisible = true;
                break;
        }

        LiveWave.InvalidateVisual();
    }

    public void TickAnimation(double phase, BluetoothWarmupState state, double liveRms)
    {
        if (_visualMode == PillVisualMode.Hidden || _transientFlashActive) return;

        _pulseTick += 0.088;
        if (state == BluetoothWarmupState.WarmingUp)
        {
            StatusDot.Opacity = 0.40 + 0.60 * (0.5 + 0.5 * Math.Sin(_pulseTick * 1.4));
        }
        else if (state == BluetoothWarmupState.Speaking)
        {
            StatusDot.Opacity = 1.0;
            LiveWave.Phase = phase * 1.45;

            var targetAmp = PillMetrics.ComputeTargetWaveAmplitude(liveRms);
            var lerp = targetAmp > _smoothAmp ? 0.44 : 0.22;
            _smoothAmp = _smoothAmp * (1.0 - lerp) + targetAmp * lerp;
            if (_smoothAmp < 0.018) _smoothAmp = 0.0;

            // Voice-reactive dot smoothly scales from 7.5px (silent) -> 9.5px (loud)!
            var dotSz = PillMetrics.DotSizeForAmplitude(_smoothAmp);
            StatusDot.Width = dotSz;
            StatusDot.Height = dotSz;

            // Push into rolling traveling envelope ring every 2 ticks (~32ms) so wave propagates cleanly leftwards
            if ((++_ringSampleCounter % 2) == 0)
                LiveWave.PushEnvelopeSample(_smoothAmp);
            else
                LiveWave.InvalidateVisual();

            if (_speakingStartUtc.HasValue)
            {
                var elapsed = DateTimeOffset.UtcNow - _speakingStartUtc.Value;
                var showTimer = PillMetrics.ShouldShowTimer(_visualMode, elapsed);
                if (showTimer)
                {
                    if (!TimerText.IsVisible)
                    {
                        TimerText.IsVisible = true;
                        PillContainer.Width = PillMetrics.ExpandedTimerWidth;
                    }
                    TimerText.Opacity = 1.0;
                    TimerText.Text = PillMetrics.FormatElapsed(elapsed);
                }
            }
        }
        else if (state == BluetoothWarmupState.PausedDropout)
        {
            StatusDot.Opacity = 0.85;
            LiveWave.Phase = phase;
        }
        else if (state == BluetoothWarmupState.Finalizing)
        {
            var trackW = Math.Max(40.0, ProcessingTrack.Bounds.Width > 0 ? ProcessingTrack.Bounds.Width : 108.0);
            var gliderW = ProcessingGlider.Width;
            var maxTravel = Math.Max(0.0, trackW - gliderW);
            var t = (Math.Sin(_pulseTick * 1.50) + 1.0) * 0.5;
            ProcessingGlider.Margin = new Thickness(t * maxTravel, 0, 0, 0);
        }
    }

    /// <summary>Sets a deterministic visual frame state (used strictly for automated visual verification).</summary>
    public void ApplyPreviewSnapshot(PillVisualMode mode, double[]? envelopePreview = null, double dotAmp = 0.0, string? elapsedText = null, double gliderFraction = 0.40, WriteLanguageMode? writeMode = null)
    {
        StopAllTransientTimers();
        _transientFlashActive = false;
        if (writeMode.HasValue) SetWriteMode(writeMode.Value);

        var savedPillTr = PillContainer.Transitions;
        var savedRootTr = RootStack.Transitions;
        var savedContentTr = NormalContentGrid.Transitions;
        var savedTimerTr = TimerText.Transitions;
        var savedDotTr = StatusDot.Transitions;
        PillContainer.Transitions = null;
        RootStack.Transitions = null;
        NormalContentGrid.Transitions = null;
        TimerText.Transitions = null;
        StatusDot.Transitions = null;

        try
        {
            var palette = ThemeManager.Current;
            var accentColor = Color.Parse(palette.AccentPrimary);
            var accentBrush = new SolidColorBrush(accentColor);
            var dashBrush = new SolidColorBrush(Color.Parse(palette.DashColor));

            _visualMode = mode;
            ToastBorder.IsVisible = false;
            RootStack.Opacity = 1;
            RootStack.RenderTransform = new TranslateTransform(0, 0);
            NothingHeardPanel.IsVisible = false;
            DiscardedText.IsVisible = false;

            if (mode == PillVisualMode.DoneFlash)
            {
                NormalContentGrid.IsVisible = false;
                NormalContentGrid.Opacity = 0;
                DoneBar.IsVisible = true;
                DoneBar.Background = accentBrush;
                DoneBar.BoxShadow = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 0, Blur = 10, Color = Color.FromArgb(0x99, accentColor.R, accentColor.G, accentColor.B) });
                PillContainer.Width = PillMetrics.DoneMiniWidth;
                PillContainer.Height = PillMetrics.DoneMiniHeight;
                PillContainer.CornerRadius = new CornerRadius(PillMetrics.DoneMiniCornerRadius);
                PillContainer.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, accentColor.R, accentColor.G, accentColor.B));
                return;
            }

            if (mode == PillVisualMode.NothingHeard)
            {
                NormalContentGrid.IsVisible = false;
                NormalContentGrid.Opacity = 0;
                DoneBar.IsVisible = false;
                NothingHeardPanel.IsVisible = true;
                PillContainer.Width = PillMetrics.NothingHeardWidth;
                PillContainer.Height = PillMetrics.CapsuleHeight;
                PillContainer.CornerRadius = new CornerRadius(PillMetrics.CapsuleCornerRadius);
                PillContainer.BorderBrush = new SolidColorBrush(Color.Parse(palette.BorderPill));
                return;
            }

            if (mode == PillVisualMode.Discarded)
            {
                NormalContentGrid.IsVisible = false;
                NormalContentGrid.Opacity = 0;
                DoneBar.IsVisible = false;
                DiscardedText.IsVisible = true;
                PillContainer.Width = PillMetrics.DiscardedWidth;
                PillContainer.Height = PillMetrics.CapsuleHeight;
                PillContainer.CornerRadius = new CornerRadius(PillMetrics.CapsuleCornerRadius);
                PillContainer.BorderBrush = new SolidColorBrush(Color.Parse(palette.BorderPill));
                return;
            }

            DoneBar.IsVisible = false;
            NormalContentGrid.IsVisible = true;
            NormalContentGrid.Opacity = 1;
            GlowHalo.IsVisible = false;
            WarmupText.IsVisible = false;
            LiveWave.IsVisible = false;
            LiveWave.IsDashed = false;
            ProcessingTrack.IsVisible = false;
            DotHost.IsVisible = true;
            TimerText.IsVisible = !string.IsNullOrEmpty(elapsedText);
            TimerText.Opacity = !string.IsNullOrEmpty(elapsedText) ? 1.0 : 0.0;
            if (!string.IsNullOrEmpty(elapsedText))
                TimerText.Text = elapsedText;

            PillContainer.Height = PillMetrics.CapsuleHeight;
            PillContainer.CornerRadius = new CornerRadius(PillMetrics.CapsuleCornerRadius);
            PillContainer.Width = mode == PillVisualMode.Processing
                ? PillMetrics.ProcessingWidth
                : !string.IsNullOrEmpty(elapsedText) ? PillMetrics.ExpandedTimerWidth : PillMetrics.CompactWidth;

            switch (mode)
            {
                case PillVisualMode.WarmingUp:
                    PillContainer.BorderBrush = new SolidColorBrush(Color.Parse(palette.BorderPill));
                    StatusDot.Fill = Brushes.Transparent;
                    StatusDot.Stroke = dashBrush;
                    StatusDot.StrokeThickness = 1.5;
                    StatusDot.Width = 8.0;
                    StatusDot.Height = 8.0;
                    WarmupText.IsVisible = true;
                    break;
                case PillVisualMode.Speaking:
                    PillContainer.BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, accentColor.R, accentColor.G, accentColor.B));
                    GlowHalo.IsVisible = true;
                    GlowHalo.Fill = new SolidColorBrush(Color.FromArgb(0x45, accentColor.R, accentColor.G, accentColor.B));
                    StatusDot.Fill = accentBrush;
                    StatusDot.Stroke = null;
                    var dsz = PillMetrics.DotSizeForAmplitude(dotAmp);
                    StatusDot.Width = dsz;
                    StatusDot.Height = dsz;
                    LiveWave.IsVisible = true;
                    LiveWave.PureWhiteLine = true;
                    LiveWave.Phase = 1.25;
                    if (envelopePreview is not null)
                        LiveWave.SeedPreviewEnvelope(envelopePreview);
                    else
                        LiveWave.ResetEnvelope();
                    break;
                case PillVisualMode.PausedDropout:
                    PillContainer.BorderBrush = new SolidColorBrush(Color.Parse(palette.BorderPill));
                    StatusDot.Fill = Brushes.Transparent;
                    StatusDot.Stroke = dashBrush;
                    StatusDot.StrokeThickness = 1.5;
                    StatusDot.Width = 8.0;
                    StatusDot.Height = 8.0;
                    LiveWave.IsVisible = true;
                    LiveWave.IsDashed = true;
                    break;
                case PillVisualMode.Processing:
                    PillContainer.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, accentColor.R, accentColor.G, accentColor.B));
                    DotHost.IsVisible = false;
                    ProcessingTrack.IsVisible = true;
                    ProcessingGlider.Background = accentBrush;
                    ProcessingGlider.Margin = new Thickness(Math.Clamp(gliderFraction, 0, 1) * 86.0, 0, 0, 0);
                    break;
            }
            LiveWave.InvalidateVisual();
        }
        finally
        {
            PillContainer.Transitions = savedPillTr;
            RootStack.Transitions = savedRootTr;
            NormalContentGrid.Transitions = savedContentTr;
            TimerText.Transitions = savedTimerTr;
            StatusDot.Transitions = savedDotTr;
        }
    }
}
