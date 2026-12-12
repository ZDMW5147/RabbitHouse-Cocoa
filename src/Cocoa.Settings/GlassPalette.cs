using System.Windows;
using System.Windows.Media;
using Cocoa.Core;

namespace Cocoa.Settings;

/// <summary>
/// Holds live mutable Glassmorphism brushes for C# code consumers and syncs fresh frozen
/// copies into Window.Resources for declarative XAML {DynamicResource} styles.
/// </summary>
internal sealed class GlassPalette
{
    public SolidColorBrush ContentBrush { get; } = new(Colors.Transparent);
    public SolidColorBrush PaneBrush { get; } = new();
    public SolidColorBrush CardBrush { get; } = new();
    public SolidColorBrush CardHoverBrush { get; } = new();
    public SolidColorBrush CardPressedBrush { get; } = new();
    public SolidColorBrush StrokeBrush { get; } = new();
    public SolidColorBrush DividerBrush { get; } = new();
    public SolidColorBrush InkBrush { get; } = new();
    public SolidColorBrush MutedBrush { get; } = new();
    public SolidColorBrush AccentBrush { get; } = new();
    public SolidColorBrush AccentHoverBrush { get; } = new();
    public SolidColorBrush AccentPressedBrush { get; } = new();
    public SolidColorBrush AccentTextBrush { get; } = new();
    public SolidColorBrush AccentSubtleBrush { get; } = new();
    public SolidColorBrush ControlFillBrush { get; } = new();
    public SolidColorBrush ControlTrackBrush { get; } = new();
    public SolidColorBrush KnobBrush { get; } = new();
    public SolidColorBrush CaptionHoverBrush { get; } = new();
    public SolidColorBrush CloseHoverBrush { get; } = new(Color.FromArgb(228, 196, 43, 28));
    public SolidColorBrush WarnFillBrush { get; } = new();
    public SolidColorBrush WarnBorderBrush { get; } = new();
    public SolidColorBrush HeroOutlineBrush { get; } = new();
    public SolidColorBrush PortraitHaloBrush { get; } = new();


    private readonly GradientStop _heroStart = new() { Offset = 0 };
    private readonly GradientStop _heroEnd = new() { Offset = 1 };
    public LinearGradientBrush HeroFillBrush { get; }

    public Color PaneTint { get; private set; }

    public GlassPalette()
    {
        HeroFillBrush = new LinearGradientBrush(
            new GradientStopCollection { _heroStart, _heroEnd },
            new Point(0, 0), new Point(1, 1));
    }

    public void Apply(BackdropPreference preset, bool dark, bool paneOverlaysPage)
    {
        if (SystemParameters.HighContrast)
        {
            ApplyHighContrast();
            return;
        }

        // Keep text readable on windows whose native backdrop follows the system theme.
        // The tint remains translucent so desktop color still comes through.
        ContentBrush.Color = (preset, dark) switch
        {
            (BackdropPreference.Blur, true) => Color.FromArgb(174, 10, 13, 33),
            (BackdropPreference.Acrylic, true) => Color.FromArgb(195, 14, 17, 39),
            (BackdropPreference.Mica, true) => Color.FromArgb(216, 13, 15, 42),
            (_, true) => Color.FromArgb(210, 9, 13, 45),
            (BackdropPreference.Blur, false) => Color.FromArgb(158, 247, 250, 254),
            (BackdropPreference.Acrylic, false) => Color.FromArgb(178, 252, 244, 249),
            (BackdropPreference.Mica, false) => Color.FromArgb(166, 250, 248, 242),
            _ => Color.FromArgb(168, 225, 235, 252)
        };
        InkBrush.Color = dark ? Color.FromArgb(255, 248, 246, 250) : Color.FromArgb(255, 28, 25, 33);
        MutedBrush.Color = dark ? Color.FromArgb(255, 207, 202, 216) : Color.FromArgb(255, 48, 45, 56);

        // Distinct translucent card alpha (< 128) and lighter pane alpha (< cardAlpha) per preset.
        (Color card, Color pane) = (preset, dark) switch
        {
            (BackdropPreference.Blur, true) => (Color.FromArgb(84, 20, 24, 34), Color.FromArgb(48, 16, 19, 28)),
            (BackdropPreference.Acrylic, true) => (Color.FromArgb(64, 18, 22, 32), Color.FromArgb(34, 14, 17, 25)),
            (BackdropPreference.MicaAlt, true) => (Color.FromArgb(42, 255, 255, 255), Color.FromArgb(24, 255, 255, 255)),
            (_, true) => (Color.FromArgb(26, 255, 255, 255), Color.FromArgb(14, 255, 255, 255)),
            (BackdropPreference.Blur, false) => (Color.FromArgb(80, 252, 253, 255), Color.FromArgb(48, 243, 247, 253)),
            (BackdropPreference.Acrylic, false) => (Color.FromArgb(94, 255, 252, 255), Color.FromArgb(54, 253, 249, 253)),
            (BackdropPreference.MicaAlt, false) => (Color.FromArgb(100, 239, 246, 255), Color.FromArgb(58, 224, 237, 253)),
            _ => (Color.FromArgb(68, 255, 255, 253), Color.FromArgb(34, 255, 253, 249))
        };

        CardBrush.Color = card;
        PaneTint = pane;
        UpdatePane(dark, paneOverlaysPage);

        CardHoverBrush.Color = dark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(150, 255, 255, 255);
        CardPressedBrush.Color = dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(112, 255, 255, 255);

        StrokeBrush.Color = dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(32, 0, 0, 0);
        DividerBrush.Color = dark ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(28, 36, 28, 42);

        AccentBrush.Color = dark ? Color.FromArgb(255, 232, 134, 116) : Color.FromArgb(255, 194, 78, 65);
        AccentHoverBrush.Color = dark ? Color.FromArgb(255, 240, 152, 136) : Color.FromArgb(255, 174, 65, 53);
        AccentPressedBrush.Color = dark ? Color.FromArgb(255, 212, 114, 97) : Color.FromArgb(255, 152, 54, 43);
        AccentTextBrush.Color = dark ? Color.FromArgb(255, 28, 17, 20) : Colors.White;
        AccentSubtleBrush.Color = dark ? Color.FromArgb(44, 242, 155, 135) : Color.FromArgb(32, 200, 90, 75);

        ControlFillBrush.Color = dark ? Color.FromArgb(21, 255, 255, 255) : Color.FromArgb(148, 255, 255, 255);
        ControlTrackBrush.Color = dark ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(56, 36, 28, 44);
        KnobBrush.Color = dark ? Color.FromArgb(255, 250, 246, 248) : Colors.White;

        CaptionHoverBrush.Color = dark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0);
        WarnFillBrush.Color = dark ? Color.FromArgb(140, 62, 42, 24) : Color.FromArgb(196, 255, 244, 224);
        WarnBorderBrush.Color = dark ? Color.FromArgb(160, 224, 162, 92) : Color.FromArgb(140, 208, 132, 48);

        _heroStart.Color = dark ? Color.FromArgb(212, 52, 34, 44) : Color.FromArgb(228, 255, 245, 236);
        _heroEnd.Color = dark ? Color.FromArgb(204, 88, 50, 52) : Color.FromArgb(216, 252, 224, 206);
        HeroOutlineBrush.Color = dark ? Color.FromArgb(118, 224, 158, 136) : Color.FromArgb(140, 216, 136, 108);
        PortraitHaloBrush.Color = dark ? Color.FromArgb(64, 248, 176, 130) : Color.FromArgb(110, 255, 249, 230);

    }

    public void UpdatePane(bool dark, bool paneOverlaysPage, ResourceDictionary? resources = null)
    {
        if (SystemParameters.HighContrast)
        {
            PaneBrush.Color = SystemColors.WindowColor;
        }
        else
        {
            PaneBrush.Color = paneOverlaysPage
                ? dark ? Color.FromArgb(255, 28, 32, 42) : Color.FromArgb(255, 239, 242, 249)
                : PaneTint;
        }
        if (resources is not null)
            resources["GlassPaneBrush"] = Frozen(PaneBrush.Color);
    }

    public void SyncResources(ResourceDictionary resources)
    {
        resources["GlassContentBrush"] = Frozen(ContentBrush.Color);
        resources["GlassPaneBrush"] = Frozen(PaneBrush.Color);
        resources["GlassCardBrush"] = Frozen(CardBrush.Color);
        resources["GlassCardHoverBrush"] = Frozen(CardHoverBrush.Color);
        resources["GlassCardPressedBrush"] = Frozen(CardPressedBrush.Color);
        resources["GlassStrokeBrush"] = Frozen(StrokeBrush.Color);
        resources["GlassDividerBrush"] = Frozen(DividerBrush.Color);
        resources["GlassInkBrush"] = Frozen(InkBrush.Color);
        resources["GlassMutedBrush"] = Frozen(MutedBrush.Color);
        resources["GlassAccentBrush"] = Frozen(AccentBrush.Color);
        resources["GlassAccentHoverBrush"] = Frozen(AccentHoverBrush.Color);
        resources["GlassAccentPressedBrush"] = Frozen(AccentPressedBrush.Color);
        resources["GlassAccentTextBrush"] = Frozen(AccentTextBrush.Color);
        resources["GlassAccentSubtleBrush"] = Frozen(AccentSubtleBrush.Color);
        resources["GlassControlFillBrush"] = Frozen(ControlFillBrush.Color);
        resources["GlassControlTrackBrush"] = Frozen(ControlTrackBrush.Color);
        resources["GlassKnobBrush"] = Frozen(KnobBrush.Color);
        resources["GlassCaptionHoverBrush"] = Frozen(CaptionHoverBrush.Color);
        resources["GlassCloseHoverBrush"] = Frozen(CloseHoverBrush.Color);
        resources["GlassWarnFillBrush"] = Frozen(WarnFillBrush.Color);
        resources["GlassWarnBorderBrush"] = Frozen(WarnBorderBrush.Color);
        resources["GlassHeroFillBrush"] = FrozenGradient(_heroStart.Color, _heroEnd.Color, 1, 1);
        resources["GlassHeroOutlineBrush"] = Frozen(HeroOutlineBrush.Color);
        resources["GlassPortraitHaloBrush"] = Frozen(PortraitHaloBrush.Color);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush FrozenGradient(Color start, Color end, double endX, double endY)
    {
        var brush = new LinearGradientBrush(start, end, new Point(0, 0), new Point(endX, endY));
        brush.Freeze();
        return brush;
    }

    public static Color DropdownTint(BackdropPreference preset, bool dark) => (preset, dark) switch
    {
        (BackdropPreference.Blur, true) => Color.FromArgb(182, 24, 25, 34),
        (BackdropPreference.Blur, false) => Color.FromArgb(175, 249, 250, 254),
        (BackdropPreference.Acrylic, true) => Color.FromArgb(164, 22, 24, 33),
        (BackdropPreference.Acrylic, false) => Color.FromArgb(182, 252, 247, 251),
        (BackdropPreference.Mica, true) => Color.FromArgb(176, 28, 29, 36),
        (BackdropPreference.Mica, false) => Color.FromArgb(174, 249, 249, 245),
        (BackdropPreference.MicaAlt, true) => Color.FromArgb(174, 26, 30, 40),
        _ => Color.FromArgb(176, 230, 239, 253)
    };

    private void ApplyHighContrast()
    {
        if (!ContentBrush.IsFrozen) ContentBrush.Color = SystemColors.WindowColor;
        PaneTint = SystemColors.WindowColor;
        PaneBrush.Color = SystemColors.WindowColor;
        CardBrush.Color = SystemColors.WindowColor;
        CardHoverBrush.Color = SystemColors.HighlightColor;
        CardPressedBrush.Color = SystemColors.HighlightColor;
        StrokeBrush.Color = SystemColors.WindowTextColor;
        DividerBrush.Color = SystemColors.WindowTextColor;
        InkBrush.Color = SystemColors.WindowTextColor;
        MutedBrush.Color = SystemColors.WindowTextColor;
        AccentBrush.Color = SystemColors.HighlightColor;
        AccentHoverBrush.Color = SystemColors.HighlightColor;
        AccentPressedBrush.Color = SystemColors.HighlightColor;
        AccentTextBrush.Color = SystemColors.HighlightTextColor;
        AccentSubtleBrush.Color = SystemColors.WindowColor;
        ControlFillBrush.Color = SystemColors.ControlColor;
        ControlTrackBrush.Color = SystemColors.WindowTextColor;
        KnobBrush.Color = SystemColors.WindowTextColor;
        CaptionHoverBrush.Color = SystemColors.HighlightColor;
        WarnFillBrush.Color = SystemColors.WindowColor;
        WarnBorderBrush.Color = SystemColors.WindowTextColor;
        _heroStart.Color = SystemColors.WindowColor;
        _heroEnd.Color = SystemColors.WindowColor;
        HeroOutlineBrush.Color = SystemColors.WindowTextColor;
        PortraitHaloBrush.Color = Colors.Transparent;
    }
}
