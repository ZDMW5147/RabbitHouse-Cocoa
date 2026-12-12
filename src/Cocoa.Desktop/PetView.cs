using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Cocoa.Core;

namespace Cocoa.Desktop;

public sealed class PetView : FrameworkElement
{
    public static readonly Rect SpriteRect = new(132, 78.75, 216, 234);
    public const double CanvasWidth = 480, CanvasHeight = 330;
    private static readonly Brush FootHitBrush = ColorBrush("#01000000");
    private static readonly Brush GoldStar = ColorBrush("#FFD45C");
    private static readonly Pen StarOutline = Outline("#9E681E", .8);
    private static readonly Pen ZoneOutline = Outline("#FF7F50", 1);
    private static readonly Pen ZoneDivider = Outline("#FF7F50", .7);
    private static readonly Point MagicCircleCenter = new(170, 169);
    private static readonly Geometry MagicCircleShape = MakeMagicCircle();
    private static readonly Pen MagicCircleGlow = Outline("#508D42D6", 3.7);
    private static readonly Pen MagicCircleInk = Outline("#EE8740C6", 1.6);
    private static readonly Brush MagicCircleTint = ColorBrush("#20874BCD");
    private static readonly Brush MagicCircleAccent = ColorBrush("#F0BE8DF0");
    private static readonly double[] ZoneDividers = [.48, .55, .77, .85];
    private static readonly Typeface BubbleTypeface = new("Microsoft YaHei UI");
    private static readonly Typeface PauseTypeface = new("Segoe UI");
    private static readonly CultureInfo BubbleCulture = CultureInfo.GetCultureInfo("zh-CN");
    private static readonly Brush PauseInk = ColorBrush("#BB8290");
    private static readonly Geometry BubbleTail = MakeBubbleTail();
    private static readonly BubblePalette DarkBubble = new(ColorBrush("#F3E2E6"), ColorBrush("#332C33"), Outline("#62515E", 1));
    private static readonly BubblePalette LightBubble = new(ColorBrush("#694A50"), ColorBrush("#FFF9F3"), Outline("#ECCFC8", 1));
    private (string Text, bool Dark, double Dpi) _bubbleKey;
    private FormattedText? _formattedBubble;
    private double _pauseDpi;
    private FormattedText? _formattedPause;

    private sealed record BubblePalette(Brush Ink, Brush Fill, Pen Border);
    public Rect FrameRect => Frame?.PixelWidth == 384 ? new Rect(24, 29.25, 432, 288) : SpriteRect;
    public SpriteFrame? Frame { get; set; }
    public string Bubble { get; set; } = "";
    public bool ShowBubble { get; set; }
    public bool DebugZones { get; set; }
    public bool PauseBadge { get; set; }
    public bool DarkTheme { get; set; }
    public bool TripEnabled { get; set; }
    public double DizzyOpacity { get; set; }
    public double DizzyPhase { get; set; }
    internal double? MagicCircleAngle { get; set; }

    public PetView() => RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

    internal Rect TripZone
    {
        get
        {
            if (!TripEnabled || Frame is not { } frame || frame.FootBounds.IsEmpty) return Rect.Empty;
            var feet = frame.FootBounds;
            var bounds = FrameRect;
            double scaleX = bounds.Width / frame.PixelWidth;
            double scaleY = bounds.Height / frame.PixelHeight;
            return new Rect(bounds.X + feet.X * scaleX - 7, bounds.Y + feet.Y * scaleY - 3,
                feet.Width * scaleX + 14, feet.Height * scaleY + 9);
        }
    }

    public BodyZone HitZone(Point point)
    {
        if (TripZone.Contains(point)) return BodyZone.Feet;
        return Frame?.Hit((point.X - FrameRect.X) / FrameRect.Width, (point.Y - FrameRect.Y) / FrameRect.Height) ?? BodyZone.None;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        // Windows ignores zero-alpha pixels in layered windows. Keep just the
        // walking feet's small hit area reachable, including gaps between steps.
        if (TripZone is { IsEmpty: false } feet) dc.DrawRectangle(FootHitBrush, null, feet);
        if (Frame is { } sprite) dc.DrawImage(sprite.Bitmap, DrawBounds(sprite.BitmapBounds, sprite));
        if (MagicCircleAngle is { } angle) DrawMagicCircle(dc, angle);
        if (DizzyOpacity > 0 && Frame is { } frame) DrawDizzyStars(dc, frame);
        if (ShowBubble && Bubble.Length > 0)
        {
            DrawBubble(dc);
        }
        if (DebugZones && Frame != null)
        {
            var r = DrawBounds(Frame.HitBounds, Frame);
            dc.DrawRectangle(null, ZoneOutline, r);
            foreach (var f in ZoneDividers)
                dc.DrawLine(ZoneDivider, new Point(r.Left, r.Top + r.Height * f), new Point(r.Right, r.Top + r.Height * f));
        }
        if (PauseBadge)
        {
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (_formattedPause == null || _pauseDpi != dpi)
            {
                _pauseDpi = dpi;
                _formattedPause = new FormattedText("Ⅱ", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    PauseTypeface, 13, PauseInk, dpi);
            }
            dc.DrawText(_formattedPause, new Point(323, 302));
        }
    }

    internal static double MagicCircleRotation(double seconds) => seconds % 4 * 90;

    private static void DrawMagicCircle(DrawingContext dc, double angle)
    {
        var matrix = Matrix.Identity;
        matrix.Rotate(angle);
        matrix.Translate(MagicCircleCenter.X, MagicCircleCenter.Y);
        dc.PushTransform(new MatrixTransform(matrix));
        dc.DrawEllipse(MagicCircleTint, null, new Point(), 26, 26);
        dc.DrawGeometry(null, MagicCircleGlow, MagicCircleShape);
        dc.DrawGeometry(null, MagicCircleInk, MagicCircleShape);
        dc.DrawEllipse(MagicCircleAccent, MagicCircleInk, new Point(0, -24), 2.5, 2.5);
        dc.Pop();
    }

    private static Geometry MakeMagicCircle()
    {
        var lines = new StreamGeometry();
        using (var context = lines.Open())
        {
            foreach (double offset in new[] { -90d, -30d })
            {
                Point Vertex(int i)
                {
                    double theta = (offset + i * 120) * Math.PI / 180;
                    return new Point(19 * Math.Cos(theta), 19 * Math.Sin(theta));
                }
                context.BeginFigure(Vertex(0), false, true);
                context.LineTo(Vertex(1), true, true);
                context.LineTo(Vertex(2), true, true);
            }
        }
        var circle = new GeometryGroup();
        circle.Children.Add(new EllipseGeometry(new Point(), 26, 26));
        circle.Children.Add(new EllipseGeometry(new Point(), 22, 22));
        circle.Children.Add(lines);
        circle.Freeze();
        return circle;
    }

    private void DrawBubble(DrawingContext dc)
    {
        var palette = DarkTheme ? DarkBubble : LightBubble;
        var key = (Text: Bubble, Dark: DarkTheme, Dpi: VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (_formattedBubble == null || _bubbleKey != key)
        {
            _bubbleKey = key;
            _formattedBubble = new FormattedText(Bubble, BubbleCulture, FlowDirection.LeftToRight,
                BubbleTypeface, 11, palette.Ink, key.Dpi)
            {
                MaxTextWidth = 188, MaxLineCount = 2,
                Trimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center
            };
        }
        double w = Math.Min(212, Math.Max(130, _formattedBubble.Width + 24));
        double h = Math.Max(30, _formattedBubble.Height + 17);
        var rect = new Rect((480 - w) / 2, 74 - h, w, h);
        dc.DrawRoundedRectangle(palette.Fill, palette.Border, rect, 12, 12);
        dc.DrawGeometry(palette.Fill, null, BubbleTail);
        dc.DrawText(_formattedBubble, new Point((480 - 188) / 2, rect.Y + 8));
    }

    private void DrawDizzyStars(DrawingContext dc, SpriteFrame frame)
    {
        var bounds = frame.OpaqueBounds;
        var rect = FrameRect;
        double sx = rect.Width / frame.PixelWidth;
        double sy = rect.Height / frame.PixelHeight;
        double cx = rect.X + (bounds.Left + bounds.Width * .5) * sx;
        double cy = rect.Y + bounds.Top * sy + 4;
        double radius = bounds.Width * sx * .51 + 11;

        dc.PushOpacity(DizzyOpacity);
        for (int i = 0; i < 3; i++)
        {
            double phase = DizzyPhase + i * Math.Tau / 3;
            double x = cx + Math.Cos(phase) * radius;
            double y = cy + Math.Sin(phase) * 10;
            double size = 5.3 + Math.Sin(phase) * 1.3;
            var star = new StreamGeometry();
            using (var path = star.Open())
            {
                path.BeginFigure(new Point(x, y - size), true, true);
                for (int corner = 1; corner < 8; corner++)
                {
                    double angle = -Math.PI / 2 + corner * Math.PI / 4;
                    double r = corner % 2 == 0 ? size : size * .39;
                    path.LineTo(new Point(x + Math.Cos(angle) * r, y + Math.Sin(angle) * r), true, false);
                }
            }
            dc.DrawGeometry(GoldStar, StarOutline, star);
        }
        dc.Pop();
    }

    private Rect DrawBounds(Rect pixels, SpriteFrame frame)
    {
        var cel = FrameRect;
        double sx = cel.Width / frame.PixelWidth;
        double sy = cel.Height / frame.PixelHeight;
        return new Rect(cel.X + pixels.X * sx, cel.Y + pixels.Y * sy, pixels.Width * sx, pixels.Height * sy);
    }

    private static SolidColorBrush ColorBrush(string color) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); b.Freeze(); return b; }

    private static Pen Outline(string color, double width)
    {
        var pen = new Pen(ColorBrush(color), width);
        pen.Freeze();
        return pen;
    }

    private static Geometry MakeBubbleTail()
    {
        var geometry = Geometry.Parse("M 234,74 L 241,80 L 246,74 Z");
        geometry.Freeze();
        return geometry;
    }
}
