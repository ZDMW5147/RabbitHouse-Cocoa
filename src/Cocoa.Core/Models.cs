using System.Text.Json.Serialization;

namespace Cocoa.Core;

public enum BehaviorMode { Quiet, Playful, Autonomous }
public enum ThemePreference { System, Light, Dark }
public enum BackdropPreference { Blur, Acrylic, Mica, MicaAlt }
public enum ActionKind
{
    Idle, Look, Tilt, Daydream, Groom, Stretch, Walk, Run, Turn, Jump, Backstep,
    Sit, LegSwing, Yawn, Doze, Sleep, Wake, Happy, Shy, Confused, Surprised,
    Angry, Sad, Proud, Wave, Coffee, Bread, Tidy, Seek, Pet, Tickle, Evade,
    Stumble, Fall, Recover, Dragged, Land, EdgePeek, EdgeHide, EdgeReturn,
    ClimbUp, ClimbDown, BrushOff, TickleRecover, GuardWaist, Dizzy, DockWave, CatchBreath,
    TickleFlee, UseComputer, UsePhone
}
public enum BodyZone { None, Head, Body, Waist, Feet }
public enum EdgeSide { Left, Right, Bottom, Top }
public readonly record struct Vec(double X, double Y)
{
    public double Distance(Vec other) => Math.Sqrt(Math.Pow(X - other.X, 2) + Math.Pow(Y - other.Y, 2));
    public static Vec operator +(Vec a, Vec b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec operator -(Vec a, Vec b) => new(a.X - b.X, a.Y - b.Y);
}
public readonly record struct DesktopArea(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;

    public double DistanceToEdge(Vec point, EdgeSide side) => side switch
    {
        EdgeSide.Left => Math.Max(0, point.X - Left),
        EdgeSide.Right => Math.Max(0, Right - point.X),
        EdgeSide.Bottom => Math.Max(0, Bottom - point.Y),
        _ => double.PositiveInfinity
    };

    public EdgeSide? FindDockEdge(Vec point, double threshold, EdgeSide? current = null)
    {
        if (current is { } side && DistanceToEdge(point, side) <= threshold * 1.5)
            return side;

        EdgeSide nearest = EdgeSide.Left;
        foreach (var edge in new[] { EdgeSide.Right, EdgeSide.Bottom })
        {
            if (DistanceToEdge(point, edge) < DistanceToEdge(point, nearest))
                nearest = edge;
        }
        return DistanceToEdge(point, nearest) <= threshold ? nearest : null;
    }

    public Vec Clamp(Vec p, double margin) => new(
        Math.Clamp(p.X, Left + Math.Min(margin, Width / 2), Right - Math.Min(margin, Width / 2)),
        Math.Clamp(p.Y, Top + Math.Min(margin * 2, Height / 2), Bottom - 4));
}
public sealed record WorldSnapshot(Vec Cursor, double CursorSpeed, double UserIdleSeconds, int Hour,
    bool Fullscreen = false, double DpiScale = 1, bool PointerHeld = false);

public sealed class PetSettings
{
    public const string DefaultOutfitId = "rabbit-house";
    public int Version { get; set; } = 1;
    public BehaviorMode Mode { get; set; } = BehaviorMode.Autonomous;
    public ThemePreference Theme { get; set; } = ThemePreference.System;
    public BackdropPreference Backdrop { get; set; } = BackdropPreference.MicaAlt;
    public string OutfitId { get; set; } = DefaultOutfitId;
    public double Activity { get; set; } = 1;
    public double Scale { get; set; } = 1;
    public bool Topmost { get; set; } = true;
    public bool Bubbles { get; set; } = true;
    public bool Tickling { get; set; } = true;
    public bool Tripping { get; set; } = true;
    public bool ChaseCursor { get; set; } = true;
    public bool EdgePeeking { get; set; } = true;
    public bool HideOnFullscreen { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool RememberPosition { get; set; } = true;
    public string MonitorDevice { get; set; } = "";
    public double? X { get; set; }
    public double? Y { get; set; }

    public void Validate()
    {
        if (!Enum.IsDefined(Mode)) Mode = BehaviorMode.Autonomous;
        if (!Enum.IsDefined(Theme)) Theme = ThemePreference.System;
        if (!Enum.IsDefined(Backdrop)) Backdrop = BackdropPreference.MicaAlt;
        if (string.IsNullOrWhiteSpace(OutfitId)) OutfitId = DefaultOutfitId;
        Activity = double.IsFinite(Activity) ? Math.Clamp(Activity, .2, 2) : 1;
        Scale = double.IsFinite(Scale) ? Math.Clamp(Scale, .6, 1.8) : 1;
        if (X is { } x && !double.IsFinite(x)) X = null;
        if (Y is { } y && !double.IsFinite(y)) Y = null;
    }
}

public sealed class InternalState
{
    public double Mood { get; set; } = .78;
    public double Energy { get; set; } = .8;
    public double Sleepiness { get; set; } = .2;
    public double Curiosity { get; set; } = .55;
    public double Affection { get; set; } = .5;
    public double Annoyance { get; set; }
    public double Boredom { get; set; } = .2;
    public void Normalize()
    {
        Mood = Limit(Mood); Energy = Limit(Energy); Sleepiness = Limit(Sleepiness);
        Curiosity = Limit(Curiosity); Affection = Limit(Affection);
        Annoyance = Limit(Annoyance); Boredom = Limit(Boredom);
    }
    private static double Limit(double n) => double.IsFinite(n) ? Math.Clamp(n, 0, 1) : .5;
}

public sealed record DecisionScore(ActionKind Action, double Score, string Reason);
public sealed record PetEvent(double At, ActionKind Action, string Reason)
{
    public string? OutfitId { get; init; }
}

public static class ActionNames
{
    public static string Chinese(this ActionKind kind, string? outfitId = null) => kind switch
    {
        ActionKind.Idle => "安静呼吸", ActionKind.Look => "看看四周", ActionKind.Tilt => "歪头思考",
        ActionKind.Daydream => "发一会儿呆", ActionKind.Groom => "整理头发", ActionKind.Stretch => "伸个懒腰",
        ActionKind.Walk => "散步", ActionKind.Run => "小跑", ActionKind.Turn => "转过身", ActionKind.Jump => "开心跳跃",
        ActionKind.Backstep => "小步后退", ActionKind.Sit => "坐下来", ActionKind.LegSwing => "晃晃小腿",
        ActionKind.Yawn => "打哈欠", ActionKind.Doze => "坐着打盹", ActionKind.Sleep => "侧躺睡觉", ActionKind.Wake => "慢慢醒来",
        ActionKind.Happy => "好开心", ActionKind.Shy => "有点害羞", ActionKind.Confused => "疑惑", ActionKind.Surprised => "吓了一跳",
        ActionKind.Angry => "鼓起脸颊", ActionKind.Sad => "有点委屈", ActionKind.Proud => "得意一下", ActionKind.Wave => outfitId switch
        {
            "regene-play-rabbits" or "clockwork-rabbit" or "clockwork-rabbit-summer" => "托机器宠物打招呼",
            "swordswoman" => "挥剑打招呼",
            "idol" => "唱歌打招呼",
            "swimwear" => "递橙汁打招呼",
            _ => "挥手打招呼",
        },
        ActionKind.Coffee => outfitId == "swimwear" ? "喝橙汁" : "喝咖啡",
        ActionKind.Bread => "吃面包", ActionKind.Tidy => "整理制服", ActionKind.Seek => "找找你",
        ActionKind.Pet => "被摸头了", ActionKind.Tickle => "好痒呀", ActionKind.Evade => "先躲一会儿",
        ActionKind.Stumble => "踉跄了一下", ActionKind.Fall => "摔倒了", ActionKind.Recover => "努力爬起来",
        ActionKind.Dragged => "被轻轻拎起", ActionKind.Land => "重新站稳", ActionKind.EdgePeek => "偷偷探头",
        ActionKind.EdgeHide => "缩回屏幕后面", ActionKind.EdgeReturn => "从边缘钻出来",
        ActionKind.ClimbUp => "爬上梯子", ActionKind.ClimbDown => "顺着梯子下来",
        ActionKind.BrushOff => "委屈地拍掉衣服上的灰",
        ActionKind.TickleRecover => "笑完喘口气", ActionKind.GuardWaist => "红着脸护住腰侧",
        ActionKind.Dizzy => "晕乎乎地站稳", ActionKind.DockWave => "扶着边缘打招呼",
        ActionKind.CatchBreath => "闭眼喘口气", ActionKind.TickleFlee => "被挠后跑开",
        ActionKind.UseComputer => outfitId switch
        {
            PetSettings.DefaultOutfitId => "手摇研磨咖啡",
            "magic-academy" => "研究魔法阵",
            "regene-play-rabbits" => "在全息屏前敲键盘",
            "swordswoman" => "坐下磨剑",
            "idol" => "桌前挑话筒",
            "detective" => "放大镜查证据",
            "swimwear" => "坐沙滩椅喝橙汁",
            _ => "用电脑",
        },
        ActionKind.UsePhone => outfitId switch
        {
            "christmas" => "包装圣诞礼盒",
            "clockwork-rabbit" or "clockwork-rabbit-summer" => "看全息屏",
            "maid-by-rabbits" => "写菜单",
            "catgirl" => "看地图",
            "school" => "看课本",
            "magic-academy" => "看魔法书",
            "regene-play-rabbits" => "看紫色全息屏",
            "swordswoman" => "检查圣剑",
            "idol" => "调整麦克风",
            "detective" => "羽毛笔记笔记",
            "swimwear" => "给手臂抹防晒霜",
            _ => "看手机",
        },
        _ => kind.ToString()
    };
}
