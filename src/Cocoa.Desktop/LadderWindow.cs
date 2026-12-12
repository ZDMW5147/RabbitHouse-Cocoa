using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Cocoa.Core;

namespace Cocoa.Desktop;

/// <summary>A temporary click-through prop, anchored to the work area behind Cocoa.</summary>
internal sealed class LadderWindow : Window
{
    private const double LadderWidth = LadderSkin.Width;
    private readonly LadderSurface _surface = new();
    private readonly Dictionary<string, LadderSkin?> _skins = new();
    private (int X, int Y, int Width, int Height) _bounds;
    internal IntPtr Handle { get; private set; }
    internal string? DisplayedOutfit { get; private set; }
    internal Native.POINT RungProbe => new()
    {
        X = _bounds.X + (int)Math.Round(_bounds.Width * (_surface.Rungs.CoreLeft + .2 * _surface.Rungs.CoreWidth)),
        Y = _bounds.Y + (int)Math.Round(_bounds.Height - _bounds.Width * (_surface.Rungs.BottomInset + _surface.Rungs.Pitch)),
    };

    public LadderWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Width = LadderWidth;
        Height = 200;
        Content = _surface;
        _surface.ClipToBounds = true;
        SourceInitialized += (_, _) =>
        {
            Handle = new WindowInteropHelper(this).Handle;
            var style = Native.GetWindowLongPtr(Handle, Native.GwlExStyle).ToInt64();
            Native.SetWindowLongPtr(Handle, Native.GwlExStyle,
                new IntPtr(style | Native.WsExTransparent | Native.WsExNoActivate | Native.WsExToolWindow));
        };
    }

    public void Place(IntPtr pet, PetEngine engine, double scale, bool topmost)
    {
        var area = engine.Area;
        double width = Math.Min(LadderWidth * scale, area.Width);
        double left = Math.Clamp(engine.Position.X - 82 * scale, area.Left, area.Right - width);
        double top = Math.Max(area.Top, Math.Min(engine.ClimbStartY, engine.ClimbTargetY) - 178 * scale);
        double bottom = Math.Min(area.Bottom, Math.Max(engine.ClimbStartY, engine.ClimbTargetY) + 5 * scale);
        string outfitId = engine.Settings.OutfitId;
        if (!_skins.TryGetValue(outfitId, out var skin))
            _skins[outfitId] = skin = LadderSkin.Load(outfitId);
        double padding = skin is null ? 0 : LadderSkin.Padding * width / LadderWidth;
        double visualLeft = Math.Max(area.Left, left - padding);
        double visualRight = Math.Min(area.Right, left + width + padding);
        int visualX = (int)Math.Round(visualLeft);
        var bounds = (X: visualX, Y: (int)Math.Round(top),
            Width: Math.Max(1, (int)Math.Round(visualRight) - visualX),
            Height: (int)Math.Ceiling(bottom - top));
        // Match the grip and shoe registration of the two stepping sheets.
        double contactInset = engine.Action == ActionKind.ClimbDown ? 29 : 10.5;
        double lowestRung = Math.Max(engine.ClimbStartY, engine.ClimbTargetY) - contactInset * scale;
        var geometry = (Pitch: engine.ClimbRungSpacing / bounds.Width,
            BottomInset: (bounds.Y + bounds.Height - lowestRung) / bounds.Width,
            CoreLeft: (left - bounds.X) / bounds.Width, CoreWidth: width / bounds.Width);
        if (IsVisible && bounds == _bounds && geometry == _surface.Rungs && skin == _surface.Skin &&
            Topmost == topmost) return;
        _surface.Rungs = geometry;
        _surface.Skin = skin;
        DisplayedOutfit = skin is null ? null : outfitId;
        _surface.InvalidateVisual();
        Topmost = topmost;
        if (!IsVisible) Show();
        Native.SetWindowPos(Handle, pet, bounds.X, bounds.Y, bounds.Width, bounds.Height, Native.NoActivate);
        _bounds = bounds;
    }

    private sealed class LadderSurface : FrameworkElement
    {
        private static readonly Brush Edge = MakeBrush(101, 61, 49);
        private static readonly Brush Wood = MakeBrush(177, 116, 87);
        private static readonly Brush Light = MakeBrush(221, 159, 119);
        public (double Pitch, double BottomInset, double CoreLeft, double CoreWidth) Rungs { get; set; }
        public LadderSkin? Skin { get; set; }

        protected override void OnRender(DrawingContext dc)
        {
            double width = ActualWidth * Rungs.CoreWidth;
            double left = ActualWidth * Rungs.CoreLeft;
            double unit = width / LadderWidth;
            double pitch = ActualWidth * Rungs.Pitch;
            if (unit <= 0 || pitch <= 0) return;
            double lowestRung = ActualHeight - ActualWidth * Rungs.BottomInset;
            double highestRung = lowestRung;
            int rungCount = 1;
            while (highestRung - pitch > 7 * unit)
            {
                highestRung -= pitch;
                rungCount++;
            }
            if (Skin is { } skin && lowestRung > 7 * unit)
            {
                skin.Draw(dc, left, width, ActualHeight, highestRung, lowestRung, pitch, rungCount);
                return;
            }
            double x1 = left + 7 * unit, x2 = left + width - 7 * unit;
            for (double y = lowestRung; y > 7 * unit; y -= pitch)
                Beam(dc, x1, y - 3 * unit, x2 - x1, 6 * unit, unit);
            Beam(dc, left + 4 * unit, unit, 7 * unit, Math.Max(unit, ActualHeight - 2 * unit), unit);
            Beam(dc, left + width - 11 * unit, unit, 7 * unit, Math.Max(unit, ActualHeight - 2 * unit), unit);
        }

        private static void Beam(DrawingContext dc, double x, double y, double w, double h, double unit)
        {
            dc.DrawRoundedRectangle(Wood, new Pen(Edge, unit), new Rect(x, y, w, h), 2.5 * unit, 2.5 * unit);
            if (w > 3 * unit && h > 3 * unit)
                dc.DrawLine(new Pen(Light, unit), new Point(x + 1.7 * unit, y + 1.5 * unit),
                    w > h ? new Point(x + w - 2 * unit, y + 1.5 * unit) : new Point(x + 1.7 * unit, y + h - 2 * unit));
        }

        private static Brush MakeBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
