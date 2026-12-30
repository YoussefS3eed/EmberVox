using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace EmberVox.Desktop;

public enum AppThemeId
{
    OceanDark,
    OceanLight,
    EmberOrange,
    DeepTeal
}

public sealed record ThemePalette(
    AppThemeId Id,
    string Key,
    string DisplayName,
    bool IsLight,
    string Canvas,
    string CanvasRadialTop,
    string CanvasEdge,
    string WindowBorder,
    string SidebarTop,
    string SidebarMid,
    string SidebarBot,
    string CardTop,
    string CardBot,
    string Inset,
    string Trough,
    string SegmentActive,
    string PillTop,
    string PillBot,
    string Keycap,
    string InputBg,
    string NavActiveStart,
    string NavActiveMid,
    string NavActiveEnd,
    string NavActiveBorder,
    string NavHover,
    string BorderSubtle,
    string BorderDivider,
    string BorderStrong,
    string BorderPill,
    string AccentPrimary,
    string AccentGlow,
    string AccentTail,
    string AccentSoftBg,
    string AccentHoverBorder,
    string QuotaStart,
    string QuotaEnd,
    string BarTrack,
    string ChartBarMuted,
    string TextPrimary,
    string TextSecondary,
    string TextMuted,
    string CtaBg,
    string CtaHover,
    string CtaText,
    string WaveStart,
    string WaveMid,
    string WaveEnd,
    string WaveGlow,
    string DashColor,
    string PillToastBg,
    string PillToastText);

public static class ThemeManager
{
    public static readonly ThemePalette OceanDark = new(
        AppThemeId.OceanDark, "ocean-dark", "Ocean Dark", false,
        "#17212B", "#1F2E3D", "#121B24", "#2970B9EE",
        "#233241", "#212F3D", "#1D2A37",
        "#243342", "#1D2A37", "#141E27", "#111A22", "#2B3E50",
        "#1D2A37", "#141E27", "#293846", "#141E27",
        "#2F495F", "#283F53", "#233749", "#405BD0D6", "#145BD0D6",
        "#33485B", "#1F70B9EE", "#4F677B", "#405567",
        "#5BD0D6", "#70B9EE", "#3AAEB5", "#1E5BD0D6", "#885BD0D6",
        "#3C7D96", "#589EB8", "#273949", "#4A8199",
        "#FFFAFF", "#C5CFD9", "#969CA6",
        "#5BD0D6", "#72DBE0", "#17212B",
        "#5BD0D6", "#FFFAFF", "#70B9EE", "#405BD0D6", "#8FA3B5",
        "#EB141E27", "#72DBE0");

    public static readonly ThemePalette OceanLight = new(
        AppThemeId.OceanLight, "ocean-light", "Ocean Light", true,
        "#F5F7F8", "#FFFFFF", "#EDF1F4", "#CDD4DC",
        "#EFF2F4", "#EDEFF1", "#E8EBEE",
        "#FFFFFF", "#F8FAFB", "#E8E9EB", "#DFE3E8", "#FFFFFF",
        "#1E2B38", "#15202B", "#FFFFFF", "#FFFFFF",
        "#D6E7F2", "#DFECF5", "#E6F1F8", "#452672AF", "#142672AF",
        "#CDD4DC", "#16241523", "#B8C3CF", "#405567",
        "#0A6F75", "#2672AF", "#0D878E", "#160A6F75", "#880A6F75",
        "#2672AF", "#4B91C4", "#D8E0E7", "#86AFCB",
        "#241523", "#4B4652", "#6F6873",
        "#0A6F75", "#0D8289", "#FFFFFF",
        "#5BD0D6", "#FFFFFF", "#70B9EE", "#405BD0D6", "#9AB0C2",
        "#F217212B", "#72DBE0");

    public static readonly ThemePalette EmberOrange = new(
        AppThemeId.EmberOrange, "ember-orange", "Ember Orange", false,
        "#1A130F", "#241811", "#150F0C", "#26FFC396",
        "#281D17", "#231914", "#1F1611",
        "#2D2119", "#251B14", "#1D1510", "#150F0B", "#38271D",
        "#261A13", "#1B130E", "#2F221A", "#17100C",
        "#563119", "#442716", "#351F13", "#38FF9F43", "#14FF9F43",
        "#3D2B20", "#16FFC8A0", "#523829", "#543828",
        "#FF9F43", "#FFB347", "#FF7A21", "#1EFF9F43", "#77FF9F43",
        "#9C6949", "#C68E68", "#36261D", "#8F654B",
        "#FAF3EE", "#BCA394", "#9F8677",
        "#FFF5EC", "#FFE6D1", "#1A130F",
        "#FF7A21", "#FFF5EC", "#FFB347", "#3DFF8C32", "#8D7466",
        "#EB1A130F", "#FFB347");

    public static readonly ThemePalette DeepTeal = new(
        AppThemeId.DeepTeal, "deep-teal", "Deep Teal", false,
        "#0F1B1D", "#142427", "#0C1517", "#243C40",
        "#182A2D", "#16272A", "#132225",
        "#192E32", "#152629", "#112023", "#0E1A1C", "#1E3438",
        "#16282B", "#101E21", "#1A2E31", "#101D20",
        "#24484C", "#1E3E42", "#1A3539", "#33B9F36D", "#14B9F36D",
        "#243C40", "#16FFFFFF", "#2D484D", "#2C474B",
        "#B9F36D", "#CCF88E", "#8CE04B", "#1AB9F36D", "#77B9F36D",
        "#5E8B86", "#79A8A3", "#21363A", "#6F9C97",
        "#F1F6F6", "#98AFB2", "#667E82",
        "#F4F7F7", "#E2ECEC", "#0F1B1D",
        "#D4F7A4", "#FFFFFF", "#B9F36D", "#38B9F36D", "#759094",
        "#EB0F1B1D", "#B9F36D");

    public static ThemePalette Current { get; private set; } = OceanDark;

    public static AppThemeId ParseKey(string? key) => key switch
    {
        "ocean-light" => AppThemeId.OceanLight,
        "ember-orange" => AppThemeId.EmberOrange,
        "deep-teal" => AppThemeId.DeepTeal,
        _ => AppThemeId.OceanDark
    };

    public static ThemePalette GetPalette(AppThemeId id) => id switch
    {
        AppThemeId.OceanLight => OceanLight,
        AppThemeId.EmberOrange => EmberOrange,
        AppThemeId.DeepTeal => DeepTeal,
        _ => OceanDark
    };

    public static void Apply(Application app, AppThemeId id)
    {
        var p = GetPalette(id);
        Current = p;
        app.RequestedThemeVariant = p.IsLight ? ThemeVariant.Light : ThemeVariant.Dark;

        var res = app.Resources;
        SetSolid(res, "BgCanvasBrush", p.Canvas);
        SetSolid(res, "WindowBorderBrush", p.WindowBorder);
        SetSolid(res, "BgInsetBrush", p.Inset);
        SetSolid(res, "BgTroughBrush", p.Trough);
        SetSolid(res, "BgSegmentActiveBrush", p.SegmentActive);
        SetSolid(res, "BgKeycapBrush", p.Keycap);
        SetSolid(res, "BgInputBrush", p.InputBg);
        SetSolid(res, "BorderSubtleBrush", p.BorderSubtle);
        SetSolid(res, "BorderDividerBrush", p.BorderDivider);
        SetSolid(res, "BorderStrongBrush", p.BorderStrong);
        SetSolid(res, "BorderPillBrush", p.BorderPill);
        SetSolid(res, "AccentPrimaryBrush", p.AccentPrimary);
        SetSolid(res, "AccentGlowBrush", p.AccentGlow);
        SetSolid(res, "AccentSoftBgBrush", p.AccentSoftBg);
        SetSolid(res, "AccentHoverBorderBrush", p.AccentHoverBorder);
        SetSolid(res, "AccentBarTrackBrush", p.BarTrack);
        SetSolid(res, "ChartBarMutedBrush", p.ChartBarMuted);
        SetSolid(res, "TextPrimaryBrush", p.TextPrimary);
        SetSolid(res, "TextSecondaryBrush", p.TextSecondary);
        SetSolid(res, "TextMutedBrush", p.TextMuted);
        SetSolid(res, "CtaPrimaryBrush", p.CtaBg);
        SetSolid(res, "CtaPrimaryHoverBrush", p.CtaHover);
        SetSolid(res, "CtaPrimaryTextBrush", p.CtaText);
        SetSolid(res, "NavActiveBorderBrush", p.NavActiveBorder);
        SetSolid(res, "NavHoverBrush", p.NavHover);

        res["CanvasBackgroundBrush"] = new RadialGradientBrush
        {
            Center = new RelativePoint(0.18, 0.0, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.18, 0.0, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.85, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.80, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse(p.CanvasRadialTop), 0.0),
                new GradientStop(Color.Parse(p.Canvas), 0.58),
                new GradientStop(Color.Parse(p.CanvasEdge), 1.0)
            ]
        };

        res["SidebarGradientBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0.0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1.0, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse(p.SidebarTop), 0.0),
                new GradientStop(Color.Parse(p.SidebarMid), 0.58),
                new GradientStop(Color.Parse(p.SidebarBot), 1.0)
            ]
        };

        res["CardGradientBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0.0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1.0, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse(p.CardTop), 0.0),
                new GradientStop(Color.Parse(p.CardBot), 1.0)
            ]
        };

        res["PillGradientBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0.0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1.0, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse(p.PillTop), 0.0),
                new GradientStop(Color.Parse(p.PillBot), 1.0)
            ]
        };

        res["NavActivePillBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1.0, 0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse(p.NavActiveStart), 0.0),
                new GradientStop(Color.Parse(p.NavActiveMid), 0.58),
                new GradientStop(Color.Parse(p.NavActiveEnd), 1.0)
            ]
        };

        res["AccentGradientBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1.0, 0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse(p.AccentTail), 0.0),
                new GradientStop(Color.Parse(p.AccentPrimary), 0.55),
                new GradientStop(Color.Parse(p.AccentGlow), 1.0)
            ]
        };

        res["QuotaBarBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1.0, 0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse(p.QuotaStart), 0.0),
                new GradientStop(Color.Parse(p.QuotaEnd), 1.0)
            ]
        };
    }

    private static void SetSolid(IResourceDictionary res, string key, string hex) =>
        res[key] = new SolidColorBrush(Color.Parse(hex));
}
