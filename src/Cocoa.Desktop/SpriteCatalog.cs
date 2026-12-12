using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cocoa.Core;

namespace Cocoa.Desktop;

internal readonly record struct HitMask(Int32Rect Bounds, byte[] Bits)
{
    internal bool Contains(int x, int y)
    {
        x -= Bounds.X;
        y -= Bounds.Y;
        if ((uint)x >= (uint)Bounds.Width || (uint)y >= (uint)Bounds.Height) return false;
        int bit = y * Bounds.Width + x;
        return (Bits[bit >> 3] & (1 << (bit & 7))) != 0;
    }
}

internal readonly record struct BodyBounds(Rect Body, Rect Feet, HitMask? HeadOnlyMask);

public sealed class SpriteFrame
{
    public BitmapSource Bitmap { get; }
    public int PixelWidth { get; }
    public int PixelHeight { get; }
    public Rect BitmapBounds { get; }
    public Rect OpaqueBounds { get; }
    public Rect FootBounds { get; }
    internal Rect HitBounds { get; }
    public Point? DockGrip { get; }
    public string Id { get; }
    private readonly bool _headOnly;
    private readonly HitMask _hitMask;
    private readonly HitMask? _baselineHeadMask;

    internal SpriteFrame(string id, byte[] sheetPixels, int sheetStride, Int32Rect cell,
        double dpiX, double dpiY, Point? dockGrip, bool headOnly, BodyBounds? baseline, BitmapSource? detailedSheet)
    {
        Id = id;
        DockGrip = dockGrip;
        _headOnly = headOnly;
        _baselineHeadMask = baseline?.HeadOnlyMask;
        int w = PixelWidth = cell.Width;
        int h = PixelHeight = cell.Height;
        int cellOffset = cell.Y * sheetStride + cell.X * 4;
        int left = w, top = h, right = 0, bottom = 0;
        int drawLeft = w, drawTop = h, drawRight = 0, drawBottom = 0;
        for (int y = 0; y < h; y++)
        {
            int row = cellOffset + y * sheetStride;
            for (int x = 0; x < w; x++)
            {
                byte alpha = sheetPixels[row + x * 4 + 3];
                if (alpha == 0) continue;
                drawLeft = Math.Min(drawLeft, x);
                drawRight = Math.Max(drawRight, x);
                drawTop = Math.Min(drawTop, y);
                drawBottom = Math.Max(drawBottom, y);
                if (alpha <= 24) continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
        }
        if (right < left) throw new InvalidDataException("空动画帧：" + id);
        OpaqueBounds = new Rect(left, top, right - left + 1, bottom - top + 1);
        HitBounds = baseline?.Body ?? OpaqueBounds;

        // Retain the anti-aliased edge plus a few transparent pixels for
        // scaling. Hit zones still use the original cel coordinates.
        const int padding = 3;
        int x0 = Math.Max(0, drawLeft - padding);
        int y0 = Math.Max(0, drawTop - padding);
        int width = Math.Min(w, drawRight + 1 + padding) - x0;
        int height = Math.Min(h, drawBottom + 1 + padding) - y0;
        BitmapBounds = new Rect(x0, y0, width, height);
        var hitBits = new byte[(width * height + 7) / 8];
        _hitMask = new HitMask(new Int32Rect(x0, y0, width, height), hitBits);

        int stride = width * 4;
        int firstFootRow = top + (int)Math.Ceiling(OpaqueBounds.Height * .77);
        int footLeft = w, footRight = -1, footTop = h;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(stride * height);
        try
        {
            for (int row = 0; row < height; row++)
            {
                int y = y0 + row;
                Buffer.BlockCopy(sheetPixels, cellOffset + y * sheetStride + x0 * 4, buffer, row * stride, stride);
                for (int column = 0; column < width; column++)
                {
                    if (buffer[row * stride + column * 4 + 3] < 32) continue;
                    int bit = row * width + column;
                    hitBits[bit >> 3] |= (byte)(1 << (bit & 7));
                    if (y < firstFootRow) continue;
                    int x = x0 + column;
                    footLeft = Math.Min(footLeft, x);
                    footRight = Math.Max(footRight, x);
                    footTop = Math.Min(footTop, y);
                }
            }
            // Create a standalone WIC bitmap so retaining a cel cannot
            // keep its decoded atlas or the temporary buffer alive.
            var detailedBitmap = detailedSheet is null ? null :
                CopyDetailedBitmap(detailedSheet, cell.X + x0, cell.Y + y0, width, height, dpiX, dpiY);
            Bitmap = detailedBitmap ?? BitmapSource.Create(width, height, dpiX, dpiY,
                PixelFormats.Pbgra32, null, buffer, stride);
            Bitmap.Freeze();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        FootBounds = baseline?.Feet ?? (footRight >= footLeft
            ? new Rect(footLeft, footTop, footRight - footLeft + 1, bottom - footTop + 1)
            : Rect.Empty);
    }

    internal bool IsHitPixel(int x, int y) => _hitMask.Contains(x, y);

    private static BitmapSource? CopyDetailedBitmap(BitmapSource sheet, int x, int y, int width,
        int height, double dpiX, double dpiY)
    {
        var crop = new Int32Rect(x * 2, y * 2, width * 2, height * 2);
        int stride = checked(crop.Width * 4);
        int length = checked(stride * crop.Height);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            sheet.CopyPixels(crop, buffer, stride, 0);
            // An empty cell in a partially upgraded sheet retains its original art.
            for (int i = 3; i < length; i += 4)
                if (buffer[i] > 24)
                    return BitmapSource.Create(crop.Width, crop.Height, dpiX * 2, dpiY * 2,
                        PixelFormats.Pbgra32, null, buffer, stride);
            return null;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal BodyBounds GetBodyBounds() => new(HitBounds, FootBounds, _headOnly ? _baselineHeadMask ?? _hitMask : null);

    public BodyZone Hit(double u, double v)
    {
        if (u < 0 || u >= 1 || v < 0 || v >= 1) return BodyZone.None;
        int x = (int)(u * PixelWidth), y = (int)(v * PixelHeight);
        if (!IsHitPixel(x, y)) return BodyZone.None;
        if (!HitBounds.Contains(x, y))
            return _headOnly ? BodyZone.None : BodyZone.Body;
        var ry = (y - HitBounds.Top) / HitBounds.Height;
        var rx = (x - HitBounds.Left) / HitBounds.Width;
        // Props fitted to another outfit may reach the upper part of the original cel.
        // Require alpha in the original head silhouette as well as the active cel.
        if (_headOnly)
            return ry < .43 && (_baselineHeadMask?.Contains(x, y) ?? true) ? BodyZone.Head : BodyZone.None;
        if (ry < .48) return BodyZone.Head;
        if (ry > .85) return BodyZone.Feet;
        if (ry > .55 && ry < .77 && (rx < .43 || rx > .57)) return BodyZone.Waist;
        return BodyZone.Body;
    }
}

public sealed class SpriteCatalog
{
    private sealed class CatalogFile
    {
        public Dictionary<string, FrameDef> Frames { get; set; } = new();
        public Dictionary<string, ClipDef> Clips { get; set; } = new();
    }
    private sealed class FrameDef
    {
        public string Sheet { get; set; } = "";
        public int X { get; set; }
        public int Y { get; set; }
        public int W { get; set; }
        public int H { get; set; }
        public double? GripX { get; set; }
        public double? GripY { get; set; }
        public bool HeadOnly { get; set; }
    }
    private sealed class ClipDef
    { public string[] Frames { get; set; } = []; public int[] Durations { get; set; } = []; public bool Loop { get; set; } = true; }
    private readonly Dictionary<string, SpriteFrame> _frames;
    private readonly Dictionary<string, ClipDef> _clips;
    public int FrameCount => _frames.Count;
    public IEnumerable<string> ClipNames => _clips.Keys;
    internal IEnumerable<SpriteFrame> Frames => _frames.Values;
    public SpriteCatalog(string root) : this(new Layout(root).Open(Path.Combine(root, "assets", "sprites"))) { }

    private SpriteCatalog(SpriteCatalog catalog) : this(catalog._frames, catalog._clips) { }

    private SpriteCatalog(Dictionary<string, SpriteFrame> frames, Dictionary<string, ClipDef> clips)
    {
        _frames = frames;
        _clips = clips;
    }

    internal sealed class Layout
    {
        private readonly CatalogFile _file;
        private readonly ILookup<string, KeyValuePair<string, FrameDef>> _sheets;
        private readonly Dictionary<string, (int Width, int Height)> _sizes = new();

        internal Layout(string root)
        {
            _file = JsonSerializer.Deserialize<CatalogFile>(File.ReadAllText(Path.Combine(root, "config", "animations.json")),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException("动画清单为空");
            _sheets = _file.Frames.ToLookup(pair => pair.Value.Sheet);
            ValidateClips(_file.Clips);
            foreach (var kind in Enum.GetValues<ActionKind>())
                if (!_file.Clips.ContainsKey(kind.ToString())) throw new InvalidDataException("缺少动作：" + kind);
        }

        internal bool HasAllSheets(string directory) =>
            _sheets.All(group => File.Exists(Path.Combine(directory, group.Key)));

        internal SpriteCatalog Open(string directory, IReadOnlyDictionary<string, BodyBounds>? bodyBounds = null)
        {
            var frames = new Dictionary<string, SpriteFrame>();
            ReadSheets(directory, frames, bodyBounds);
            return new SpriteCatalog(frames, ReadClips(directory));
        }

        internal IReadOnlyDictionary<string, BodyBounds>? OpenComputerHitReference(string directory)
        {
            const string sheet = "cocoa-computer.png";
            if (!File.Exists(Path.Combine(directory, sheet))) return null;
            var frames = new Dictionary<string, SpriteFrame>();
            ReadSheets(directory, frames, null, sheet);
            return frames.ToDictionary(pair => pair.Key, pair => pair.Value.GetBodyBounds());
        }

        internal void Validate(string directory)
        {
            ReadSheets(directory, null, null);
            ReadClips(directory);
        }

        private void ValidateClips(Dictionary<string, ClipDef> clips)
        {
            foreach (var (id, clip) in clips)
            {
                if (clip is null || clip.Frames is null || clip.Durations is null ||
                    clip.Frames.Length == 0 || clip.Frames.Length != clip.Durations.Length ||
                    clip.Durations.Any(d => d <= 0) || clip.Frames.Any(f => f is null || !_file.Frames.ContainsKey(f)))
                    throw new InvalidDataException("动画配置无效：" + id);
            }
        }

        private Dictionary<string, ClipDef> ReadClips(string directory)
        {
            var path = Path.Combine(directory, "outfit-clips.json");
            if (!File.Exists(path))
                return _file.Clips;

            var replacements = JsonSerializer.Deserialize<Dictionary<string, ClipDef>>(
                File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidDataException("服装动画清单为空");
            ValidateClips(replacements);
            var clips = new Dictionary<string, ClipDef>(_file.Clips);
            foreach (var (id, clip) in replacements)
            {
                if (!clips.ContainsKey(id))
                    throw new InvalidDataException("服装动画配置中没有对应动作：" + id);
                clips[id] = clip;
            }
            return clips;
        }

        private void ReadSheets(string directory, Dictionary<string, SpriteFrame>? frames,
            IReadOnlyDictionary<string, BodyBounds>? bodyBounds, string? onlySheet = null)
        {
            byte[] pixels = [];
            string detailedDirectory = Path.Combine(directory, "high-resolution");
            bool useDetailedSprites = frames is not null && Directory.Exists(detailedDirectory);
            foreach (var group in _sheets)
            {
                if (onlySheet is not null && group.Key != onlySheet) continue;
                using var stream = File.OpenRead(Path.Combine(directory, group.Key));
                var decoded = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None).Frames[0];
                var size = (decoded.PixelWidth, decoded.PixelHeight);
                if (_sizes.TryGetValue(group.Key, out var expected) && size != expected)
                    throw new InvalidDataException("图集尺寸与原版不符：" + group.Key);
                _sizes[group.Key] = size;
                BitmapSource sheet = decoded.Format == PixelFormats.Pbgra32
                    ? decoded
                    : new FormatConvertedBitmap(decoded, PixelFormats.Pbgra32, null, 0);
                int stride = checked(size.PixelWidth * 4);
                int byteCount = checked(stride * size.PixelHeight);
                if (pixels.Length < byteCount) pixels = new byte[byteCount];
                sheet.CopyPixels(pixels, stride, 0);
                BitmapSource? detailedSheet = useDetailedSprites
                    ? ReadDetailedSheet(Path.Combine(detailedDirectory, group.Key), size.PixelWidth, size.PixelHeight)
                    : null;
                foreach (var (id, def) in group)
                {
                    if (def.X < 0 || def.Y < 0 || def.W <= 0 || def.H <= 0 ||
                        def.W > size.PixelWidth - def.X || def.H > size.PixelHeight - def.Y)
                        throw new InvalidDataException("动画帧超出图集：" + id);
                    if (frames is null)
                    {
                        if (!HasVisiblePixels(pixels, stride, def))
                            throw new InvalidDataException("空动画帧：" + id);
                        continue;
                    }
                    Point? grip = def.GripX is { } x && def.GripY is { } y ? new Point(x, y) : null;
                    var cell = new Int32Rect(def.X, def.Y, def.W, def.H);
                    BodyBounds? baseline = bodyBounds is not null && bodyBounds.TryGetValue(id, out var shared)
                        ? shared : null;
                    frames.Add(id, new SpriteFrame(id, pixels, stride, cell, sheet.DpiX, sheet.DpiY, grip,
                        def.HeadOnly, baseline, detailedSheet));
                }
            }
        }

        private static BitmapSource? ReadDetailedSheet(string path, int baseWidth, int baseHeight)
        {
            if (!File.Exists(path)) return null;
            try
            {
                using var stream = File.OpenRead(path);
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (frame.PixelWidth != baseWidth * 2 || frame.PixelHeight != baseHeight * 2)
                    throw new InvalidDataException("高清图集尺寸必须是原图集的两倍。");
                return frame.Format == PixelFormats.Pbgra32
                    ? frame
                    : new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                FormatException or NotSupportedException or System.Runtime.InteropServices.COMException)
            {
                Program.Log($"已回退到常规图集（{path}）：{ex.Message}");
                return null;
            }
        }

        private static bool HasVisiblePixels(byte[] pixels, int stride, FrameDef frame)
        {
            int alphaOffset = frame.X * 4 + 3;
            for (int y = frame.Y; y < frame.Y + frame.H; y++)
            {
                int start = y * stride + alphaOffset;
                int end = start + frame.W * 4;
                for (int i = start; i < end; i += 4)
                    if (pixels[i] > 24) return true;
            }
            return false;
        }
    }
    public SpriteFrame Get(ActionKind action, double seconds, int facing = 1, int variant = 0, double touchAge = 0,
        EdgeSide side = EdgeSide.Bottom, bool fallen = false, int gaze = 0, bool docked = false, bool dizzy = false,
        double? playbackCycles = null)
    {
        string key = action.ToString();
        if((action==ActionKind.Look || action==ActionKind.Idle && seconds%4.85<3) && gaze!=0)
        {
            var gazeKey="Look."+(gaze switch{-1=>"Left",1=>"Right",-2=>"Up",_=>"Down"});
            if(_clips.ContainsKey(gazeKey))key=gazeKey;
        }
        if (action == ActionKind.EdgePeek && docked) key += ".Dock";
        if (action is ActionKind.EdgePeek or ActionKind.DockWave && _clips.ContainsKey(key + "." + side)) key += "." + side;
        if (action == ActionKind.Dragged && dizzy && _clips.ContainsKey("Dragged.Dizzy")) key = "Dragged.Dizzy";
        if (fallen && action is ActionKind.Sad or ActionKind.Angry && _clips.ContainsKey(key + ".Fallen")) key += ".Fallen";
        if (action is ActionKind.Walk or ActionKind.Run or ActionKind.Seek or ActionKind.Evade or ActionKind.TickleFlee or
                ActionKind.Backstep or ActionKind.Turn or ActionKind.Stumble or ActionKind.Fall or ActionKind.Recover ||
            (fallen && action is ActionKind.Sad or ActionKind.Angry))
        {
            var directional = key + (facing < 0 ? ".Left" : ".Right");
            if (_clips.ContainsKey(directional)) key = directional;
        }
        if (action == ActionKind.Tickle && touchAge > 2.4 && _clips.ContainsKey("Tickle.Intense")) key = "Tickle.Intense";
        if (action == ActionKind.Pet && touchAge > 1.8 && _clips.ContainsKey("Pet.Long")) key = "Pet.Long";
        if (variant == 1 && _clips.ContainsKey(key + ".Alt")) key += ".Alt";
        var clip = _clips.TryGetValue(key, out var found) ? found : _clips["Idle"];
        int total = clip.Durations.Sum();
        double elapsed = Math.Max(0, playbackCycles is { } cycles ? cycles * total : seconds * 1000);
        double t = clip.Loop ? elapsed % total : Math.Min(total - 1, elapsed);
        for (int i = 0; i < clip.Frames.Length; i++) { if (t < clip.Durations[i]) return _frames[clip.Frames[i]]; t -= clip.Durations[i]; }
        return _frames[clip.Frames[^1]];
    }
}
