using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace EmberVox.Desktop;

/// <summary>
/// True traveling voice-envelope waveform matching pill_exact_states_sheet.png:
/// - Rolling 24-sample RMS ring buffer so real voice peaks ripple cleanly across the 2.0px pure white line
///   (flat where quiet, live peaks where speech arrived).
/// - Sharp pure white (#FFFFFF) 2.0px stroke with zero blurry glow halo.
/// - Calm razor-sharp flat horizontal white line during silence.
/// - Dashed moving line during Bluetooth dropout ("Pause for a moment").
/// </summary>
public sealed class WaveformControl : Control
{
    public const int EnvelopeHistoryLength = 24;

    public static readonly StyledProperty<double> PhaseProperty =
        AvaloniaProperty.Register<WaveformControl, double>(nameof(Phase));

    public static readonly StyledProperty<double> AmplitudeProperty =
        AvaloniaProperty.Register<WaveformControl, double>(nameof(Amplitude), 0.0);

    public static readonly StyledProperty<bool> IsDashedProperty =
        AvaloniaProperty.Register<WaveformControl, bool>(nameof(IsDashed));

    public static readonly StyledProperty<double> StrokeWidthProperty =
        AvaloniaProperty.Register<WaveformControl, double>(nameof(StrokeWidth), 2.0);

    public static readonly StyledProperty<bool> PureWhiteLineProperty =
        AvaloniaProperty.Register<WaveformControl, bool>(nameof(PureWhiteLine), true);

    static WaveformControl()
    {
        AffectsRender<WaveformControl>(PhaseProperty, AmplitudeProperty, IsDashedProperty, StrokeWidthProperty, PureWhiteLineProperty);
    }

    private readonly double[] _envelopeRing = new double[EnvelopeHistoryLength];
    private int _writeIndex;
    private bool _hasEnvelopeSamples;

    public double Phase { get => GetValue(PhaseProperty); set => SetValue(PhaseProperty, value); }
    public double Amplitude { get => GetValue(AmplitudeProperty); set => SetValue(AmplitudeProperty, value); }
    public bool IsDashed { get => GetValue(IsDashedProperty); set => SetValue(IsDashedProperty, value); }
    public double StrokeWidth { get => GetValue(StrokeWidthProperty); set => SetValue(StrokeWidthProperty, value); }
    public bool PureWhiteLine { get => GetValue(PureWhiteLineProperty); set => SetValue(PureWhiteLineProperty, value); }

    /// <summary>Pushes a new normalized RMS loudness value (0.0–1.0) so voice peaks travel cleanly right-to-left.</summary>
    public void PushEnvelopeSample(double normalizedAmp)
    {
        _envelopeRing[_writeIndex] = Math.Clamp(normalizedAmp, 0.0, 1.0);
        _writeIndex = (_writeIndex + 1) % EnvelopeHistoryLength;
        _hasEnvelopeSamples = true;
        InvalidateVisual();
    }

    /// <summary>Clears rolling envelope history back to silence.</summary>
    public void ResetEnvelope()
    {
        Array.Clear(_envelopeRing);
        _writeIndex = 0;
        _hasEnvelopeSamples = false;
        InvalidateVisual();
    }

    /// <summary>Seeds a deterministic traveling voice contour (quiet left, active peaks right) for preview/verification.</summary>
    public void SeedPreviewEnvelope(double[] samples)
    {
        Array.Clear(_envelopeRing);
        var count = Math.Min(samples.Length, EnvelopeHistoryLength);
        for (int i = 0; i < count; i++)
            _envelopeRing[i] = Math.Clamp(samples[i], 0.0, 1.0);
        _writeIndex = count % EnvelopeHistoryLength;
        _hasEnvelopeSamples = true;
        InvalidateVisual();
    }

    private double SampleEnvelopeAt(double t)
    {
        if (!_hasEnvelopeSamples)
            return Math.Clamp(Amplitude, 0.0, 1.0);

        // Oldest sample on the left (t = 0), newest sample on the right (t = 1)
        var pos = Math.Clamp(t, 0.0, 1.0) * (EnvelopeHistoryLength - 1);
        var idx0 = (int)Math.Floor(pos);
        var idx1 = Math.Min(EnvelopeHistoryLength - 1, idx0 + 1);
        var frac = pos - idx0;

        var ring0 = (_writeIndex + idx0) % EnvelopeHistoryLength;
        var ring1 = (_writeIndex + idx1) % EnvelopeHistoryLength;
        return _envelopeRing[ring0] * (1.0 - frac) + _envelopeRing[ring1] * frac;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 8 || h < 4) return;

        var palette = ThemeManager.Current;
        var midY = h / 2.0;

        if (IsDashed)
        {
            var dashBrush = new SolidColorBrush(Color.Parse(palette.DashColor), 0.92);
            var dashPen = new Pen(dashBrush, 2.0, new DashStyle([4.0, 3.4], -(Phase * 0.85)), PenLineCap.Round);
            context.DrawLine(dashPen, new Point(2, midY), new Point(w - 2, midY));
            return;
        }

        const int steps = 56;
        var geo = new StreamGeometry();
        bool anyVoice = false;

        using (var ctx = geo.Open())
        {
            for (int i = 0; i <= steps; i++)
            {
                var t = (double)i / steps;
                var x = 1.0 + t * (w - 2.0);
                var env = Math.Sin(t * Math.PI);
                var edgeTaper = Math.Pow(env, 0.65);

                var localAmp = SampleEnvelopeAt(t);
                if (localAmp > 0.025) anyVoice = true;

                double y;
                if (localAmp <= 0.025)
                {
                    var breath = 0.35 * Math.Sin(t * Math.PI * 2.5 + Phase * 0.30);
                    y = midY + edgeTaper * breath;
                }
                else
                {
                    var maxAmp = (h * 0.42) * localAmp;
                    var wave = 0.68 * Math.Sin(t * Math.PI * 8.4 + Phase)
                             + 0.32 * Math.Sin(t * Math.PI * 12.6 - Phase * 1.42);
                    y = midY + edgeTaper * maxAmp * wave;
                }

                if (i == 0) ctx.BeginFigure(new Point(x, y), false);
                else ctx.LineTo(new Point(x, y));
            }
        }

        if (PureWhiteLine)
        {
            var whitePen = new Pen(new SolidColorBrush(Colors.White, anyVoice ? 1.0 : 0.92), StrokeWidth, null, PenLineCap.Round, PenLineJoin.Round);
            context.DrawGeometry(null, whitePen, geo);
            return;
        }

        var strokeBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse(palette.WaveStart), 0.0),
                new GradientStop(Color.Parse(palette.WaveMid), 0.5),
                new GradientStop(Color.Parse(palette.WaveEnd), 1.0)
            ]
        };
        context.DrawGeometry(null, new Pen(strokeBrush, StrokeWidth, null, PenLineCap.Round, PenLineJoin.Round), geo);
    }
}
