using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Cocoa.Desktop;

internal sealed class LadderSkin
{
    // Matches the registered geometry from export_wardrobe_props.py.
    internal const double Width = 103;
    internal const double Padding = 18;
    private const int PixelWidth = (103 + 18 * 2) * 3;
    private const int EndHeight = 17 * 3;
    private const int Pitch = 38 * 3;
    private const int Intervals = 9;

    private readonly CroppedBitmap _top;
    private readonly CroppedBitmap[] _between = new CroppedBitmap[Intervals];
    private readonly CroppedBitmap _bottom;

    private LadderSkin(BitmapSource art)
    {
        if (art.PixelWidth != PixelWidth || art.PixelHeight != 2 * EndHeight + Intervals * Pitch)
            throw new InvalidDataException("梯子的横档坐标不符合资源规格。");
        _top = Slice(0, EndHeight);
        for (int i = 0; i < Intervals; i++)
            _between[i] = Slice(EndHeight + i * Pitch, Pitch);
        _bottom = Slice(EndHeight + Intervals * Pitch, EndHeight);

        CroppedBitmap Slice(int top, int height)
        {
            var part = new CroppedBitmap(art, new Int32Rect(0, top, PixelWidth, height));
            part.Freeze();
            return part;
        }
    }

    public static LadderSkin? Load(string outfitId)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "assets", "ladders", outfitId + ".png");
        try
        {
            using var stream = File.OpenRead(path);
            var art = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return new LadderSkin(art);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            FormatException or NotSupportedException or System.Runtime.InteropServices.COMException)
        {
            Program.Log($"梯子资源无法载入（{outfitId}）：{ex.Message}");
            return null;
        }
    }

    public void Draw(DrawingContext dc, double coreLeft, double coreWidth, double height,
        double highestRung, double lowestRung, double pitch, int rungCount)
    {
        double unit = coreWidth / Width;
        double left = coreLeft - Padding * unit;
        double width = (Width + 2 * Padding) * unit;
        const double endUnits = EndHeight / 3.0;
        double top = Math.Max(0, highestRung - endUnits * unit);
        double bottom = Math.Min(height, lowestRung + endUnits * unit);
        DrawSlice(_top, top, highestRung);

        int spans = rungCount - 1;
        int middle = Intervals / 2;
        for (int i = 0; i < spans; i++)
        {
            // Preserve the end details on short climbs and repeat the middle on long ones.
            int source = i < (spans + 1) / 2 ? Math.Min(i, middle) : Math.Max(middle, Intervals - spans + i);
            double y = highestRung + i * pitch;
            DrawSlice(_between[source], y, y + pitch);
        }

        DrawSlice(_bottom, lowestRung, bottom);

        void DrawSlice(BitmapSource sprite, double y, double end)
        {
            if (end > y) dc.DrawImage(sprite, new Rect(left, y, width, end - y));
        }
    }
}

