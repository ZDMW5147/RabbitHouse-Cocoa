using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cocoa.Core;

namespace Cocoa.Desktop;

internal static class QaRunner
{
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Native.POINT point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags,uint dx,uint dy,uint data,UIntPtr extra);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(IntPtr destination, int dx, int dy, int width, int height,
        IntPtr source, int sx, int sy, uint operation);
    private static readonly List<object> Results = new();

    public static void Render(SpriteCatalog catalog, string output)
    {
        Directory.CreateDirectory(output);
        int i = 0;
        foreach (var action in Enum.GetValues<ActionKind>())
        {
            var view = new PetView { Width = 480, Height = 330, Frame = catalog.Get(action, .5), ShowBubble = true, Bubble = action.Chinese() };
            view.Measure(new Size(480,330)); view.Arrange(new Rect(0,0,480,330)); view.UpdateLayout();
            SaveVisual(view, 480, 330, Path.Combine(output, $"{i++:00}-{action}.png"));
        }
        File.WriteAllText(Path.Combine(output,"render-result.json"), JsonSerializer.Serialize(new { ok=true, actions=i, frames=catalog.FrameCount, clips=catalog.ClipNames.Count() }, SettingsStore.JsonOptions));
    }

    public static void RenderCels(SpriteCatalog catalog, string output)
    {
        var view = new PetView { Width = 480, Height = 330 };
        view.Measure(new Size(480,330));
        view.Arrange(new Rect(0,0,480,330));
        foreach (int dpi in new[] { 96, 144, 259 })
        {
            string folder = Path.Combine(output, dpi.ToString());
            Directory.CreateDirectory(folder);
            int width = (int)Math.Ceiling(480 * dpi / 96.0);
            int height = (int)Math.Ceiling(330 * dpi / 96.0);
            foreach (var frame in catalog.Frames)
            {
                view.Frame = frame;
                view.InvalidateVisual();
                view.UpdateLayout();
                SaveVisual(view, width, height, Path.Combine(folder, frame.Id + ".png"), dpi);
            }
        }
    }

    internal static int Outfits(PetWindow pet, string reportPath)
    {
        var outfitIds = pet.Wardrobe.Available.Select(outfit => outfit.Id).ToArray();
        var initialOutfit = pet.Settings.OutfitId;
        var checks = new Dictionary<string, bool>();
        pet.Settings.Scale = 1.3;
        pet.Engine.Force(ActionKind.Walk);
        var away = new Vec(pet.Engine.Area.Left, pet.Engine.Area.Top);
        pet.Engine.Tick(.12, new WorldSnapshot(away, 0, 0, 12));
        pet.UpdateVisual();
        var state = MotionState(pet);
        string? initialFrameId = pet.View.Frame?.Id;
        var geometry = pet.Catalog.Frames.ToDictionary(frame => frame.Id,
            frame => (frame.HitBounds, frame.FootBounds, frame.DockGrip));

        foreach (string id in outfitIds.Where(id => id != initialOutfit).Append(initialOutfit))
        {
            var previous = pet.Catalog;
            checks[$"{id}: replace catalog"] = pet.ChangeOutfit(id, pet.Wardrobe.TryOpen(id)) is null && pet.Settings.OutfitId == id &&
                (outfitIds.Length == 1 || !ReferenceEquals(pet.Catalog, previous));
            checks[$"{id}: keep movement state and rendered frame ID"] =
                MotionState(pet) == state && pet.View.Frame?.Id == initialFrameId;
            checks[$"{id}: keep body zones, foot zones and dock grips"] = pet.Catalog.FrameCount == geometry.Count &&
                pet.Catalog.Frames.All(frame => geometry[frame.Id] == (frame.HitBounds, frame.FootBounds, frame.DockGrip));
            string[] expectedDetail = id switch
            {
                PetSettings.DefaultOutfitId => [.. FrameIds("computer", 6)],
                "christmas" => [.. FrameIds("phone", 6)],
                "clockwork-rabbit-summer" => ["tickle-guard.3", "rest.1", "rest.2", "rest.3"],
                "idol" => ["fall.5", "fall.7", .. FrameIds("phone", 6)],
                "magic-academy" => [.. FrameIds("gaze", 8)],
                "regene-play-rabbits" => ["drag.0", "fall.5", "fall.7"],
                "swimwear" => ["fall.7", .. FrameIds("phone", 6)],
                "swordswoman" => [.. FrameIds("idle", 6), .. FrameIds("tickle-guard", 4),
                    .. FrameIds("tidy-uniform", 6)],
                _ => [],
            };
            checks[$"{id}: exact set of detailed cels with fallback for all other frames"] =
                pet.Catalog.Frames.Where(UsesDetailedBitmap).Select(frame => frame.Id)
                    .ToHashSet().SetEquals(expectedDetail);
        }

        var previousCatalog = pet.Catalog;
        const string unavailable = "unavailable-outfit";
        string? unavailableError = pet.ChangeOutfit(unavailable, pet.Wardrobe.TryOpen(unavailable));
        checks["unavailable outfit keeps the last catalog"] = unavailableError is not null &&
            ReferenceEquals(pet.Catalog, previousCatalog) && MotionState(pet) == state;
        checks["outfit choice persists with scale"] = outfitIds.Length == 1 ||
            pet.Store.Load() is { Scale: 1.3 } loaded && loaded.OutfitId == initialOutfit;
        if (outfitIds.Contains("magic-academy"))
            CheckMagicCircle(pet, outfitIds, initialOutfit, away, reportPath, checks);
        if (pet.Wardrobe.TryOpen(PetSettings.DefaultOutfitId) is { } cafe)
        {
            checks["Rabbit House grinder plays six regular phases and loops"] =
                Enumerable.Range(0, 6).All(i => cafe.Get(ActionKind.UseComputer, i * .15 + .02).Id == $"computer.{i}") &&
                cafe.Get(ActionKind.UseComputer, .92).Id == "computer.0";
            checks["Rabbit House grinder preserves the logical grid while using double-resolution artwork"] =
                Enumerable.Range(0, 6).All(i => UsesDetailedBitmap(cafe.Get(ActionKind.UseComputer, i * .15 + .02)));
        }
        if (outfitIds.Contains("christmas") && pet.Wardrobe.TryOpen("christmas") is { } christmas)
        {
            var giftFrames = new List<string>();
            for (double t = 0; t < 8; t += .05)
            {
                string current = christmas.Get(ActionKind.UsePhone, t).Id;
                if (giftFrames.Count == 0 || giftFrames[^1] != current) giftFrames.Add(current);
            }
            checks["Christmas ties one bow and keeps holding the finished gift"] =
                giftFrames.SequenceEqual(Enumerable.Range(0, 6).Select(i => $"phone.{i}"));
            checks["Christmas gift uses double-resolution artwork"] =
                christmas.Frames.Where(frame => frame.Id.StartsWith("phone.", StringComparison.Ordinal))
                    .Count(UsesDetailedBitmap) == 6;
        }
        if (outfitIds.Contains("swimwear"))
        {
            pet.ChangeOutfit("swimwear", pet.Wardrobe.TryOpen("swimwear"));
            checks["Swimwear sunscreen uses double-resolution artwork"] =
                pet.Catalog.Frames.Where(frame => frame.Id.StartsWith("phone.", StringComparison.Ordinal))
                    .Count(UsesDetailedBitmap) == 6;
            foreach (var (action, frames) in new (ActionKind, string[])[]
            {
                (ActionKind.UseComputer, ["computer.1", "computer.2", "computer.3", "computer.4", "computer.5", "computer.0"]),
                (ActionKind.Coffee, ["daily.1", "daily.2", "daily.0"]),
                (ActionKind.Wave, ["waving.0", "waving.1", "waving.2", "waving.3"]),
                (ActionKind.UsePhone, ["phone.0", "phone.1", "phone.2", "phone.3", "phone.4", "phone.5"]),
            })
            {
                var played = new List<string>();
                for (double t = 0; t < 8; t += .05)
                {
                    string frame = pet.Catalog.Get(action, t).Id;
                    if (played.Count == 0 || played[^1] != frame) played.Add(frame);
                }
                checks[$"swimwear {action}: plays one ordered sequence and holds the last frame"] =
                    pet.Settings.OutfitId == "swimwear" && played.SequenceEqual(frames);
            }
            pet.ChangeOutfit(initialOutfit, pet.Wardrobe.TryOpen(initialOutfit));
        }
        bool passed = checks.Values.All(result => result);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllText(reportPath, JsonSerializer.Serialize(new { passed, outfitIds, initialOutfit, checks },
            SettingsStore.JsonOptions));
        return passed ? 0 : 1;
    }

    private static IEnumerable<string> FrameIds(string family, int count) =>
        Enumerable.Range(0, count).Select(index => $"{family}.{index}");

    private static bool UsesDetailedBitmap(SpriteFrame frame) => frame.PixelWidth == 384 && frame.PixelHeight == 256 &&
        frame.Bitmap.PixelWidth == frame.BitmapBounds.Width * 2 &&
        frame.Bitmap.PixelHeight == frame.BitmapBounds.Height * 2;

    private static (ActionKind Action, double Time, int Facing, Vec Position, double Scale) MotionState(PetWindow pet) =>
        (pet.Engine.Action, pet.Engine.ActionTime, pet.Engine.Facing, pet.Engine.Position, pet.Settings.Scale);

    private static void CheckMagicCircle(PetWindow pet, string[] outfitIds, string initialOutfit, Vec away,
        string reportPath, Dictionary<string, bool> checks)
    {
        const string magicAcademy = "magic-academy";
        static bool AngleIs(double? actual, double expected) =>
            actual is double value && Math.Abs(value - expected) < 1e-6;

        bool ready = pet.ChangeOutfit(magicAcademy, pet.Wardrobe.TryOpen(magicAcademy)) is null;
        var center = new Point(170, 169);
        var world = new WorldSnapshot(away, 0, 0, 12);
        pet.Engine.Force(ActionKind.UseComputer);
        pet.UpdateVisual();
        var start = pet.View.MagicCircleAngle;
        pet.Engine.Tick(.31, world);
        pet.UpdateVisual();
        double actionTime = pet.Engine.ActionTime;
        var moved = pet.View.MagicCircleAngle;
        checks["magic study follows action time"] = ready && pet.Engine.Action == ActionKind.UseComputer &&
            AngleIs(start, 0) && moved != start && AngleIs(moved, PetView.MagicCircleRotation(actionTime));
        checks["magic circle completes one rotation in four seconds"] =
            AngleIs(PetView.MagicCircleRotation(1), 90) && AngleIs(PetView.MagicCircleRotation(4.31), .31 * 90);
        checks["magic circle center passes through"] = pet.View.HitZone(center) == BodyZone.None;

        pet.Engine.Paused = true;
        pet.Engine.Tick(.35, world);
        pet.UpdateVisual();
        checks["paused magic study freezes the rotation"] =
            moved is not null && moved == pet.View.MagicCircleAngle && actionTime == pet.Engine.ActionTime;
        var study = pet.View.Frame!;
        checks["computer actions in other outfits have no magic circle"] = outfitIds
            .Where(id => id != magicAcademy)
            .All(id => pet.ChangeOutfit(id, pet.Wardrobe.TryOpen(id)) is null &&
                pet.Engine.Action == ActionKind.UseComputer && pet.View.MagicCircleAngle is null);

        pet.ChangeOutfit(magicAcademy, pet.Wardrobe.TryOpen(magicAcademy));
        pet.Engine.Paused = false;
        pet.Engine.Force(ActionKind.UsePhone);
        pet.UpdateVisual();
        checks["reading the magic book has no research circle"] =
            pet.Engine.Action == ActionKind.UsePhone && pet.View.MagicCircleAngle is null;
        pet.ChangeOutfit(initialOutfit, pet.Wardrobe.TryOpen(initialOutfit));

        var parent = Path.GetDirectoryName(Path.GetFullPath(reportPath))!;
        string preview = Path.Combine(parent, "magic-circle");
        Directory.CreateDirectory(preview);
        var view = new PetView { Width = 480, Height = 330, Frame = study };
        view.Measure(new Size(480, 330));
        view.Arrange(new Rect(0, 0, 480, 330));
        SaveVisual(view, 480, 330, Path.Combine(preview, "study-base.png"));
        for (int frame = 0; frame < 32; frame++)
        {
            view.MagicCircleAngle = PetView.MagicCircleRotation(frame / 8.0);
            view.InvalidateVisual();
            view.UpdateLayout();
            SaveVisual(view, 480, 330, Path.Combine(preview, $"rotation-{frame:00}.png"));
        }
    }

    public static async Task Integration(PetWindow pet, string output)
    {
        Directory.CreateDirectory(output);
        var originalCursor = Native.Cursor;
        var hwnd = new WindowInteropHelper(pet).Handle;
        try
        {
            pet.Settings.HideOnFullscreen = false;
            pet.Settings.Tickling = true;
            pet.Settings.Tripping = true;
            pet.Settings.EdgePeeking = true;
            pet.Settings.Scale = 1;
            pet.Settings.Topmost = true;
            PlaceForInput(pet);
            pet.ApplySettings();
            await Task.Delay(500);
            pet.Engine.Paused = true;
            pet.UpdateVisual();
            var head = FindZone(pet, BodyZone.Head);
            Check("head alpha hit zone", head.HasValue);
            var feet = FindZone(pet, BodyZone.Feet); Check("feet alpha hit zone", feet.HasValue);
            var waist = FindZone(pet, BodyZone.Waist); Check("waist alpha hit zone", waist.HasValue);
            var body = FindZone(pet, BodyZone.Body); Check("body alpha hit zone", body.HasValue);
            Check("transparent corner does not hit", pet.HitAt(LocalToScreen(pet,new Point(5,5))) == BodyZone.None);

            var corner=LocalToScreen(pet,new Point(5,150));
            SetCursorPos((int)corner.X,(int)corner.Y); await Task.Delay(250);
            Check("native transparent region passes to underlying window", GetAncestor(WindowFromPoint(new Native.POINT { X=(int)corner.X,Y=(int)corner.Y }),2) != hwnd);
            if (head is { } h)
            {
                SetCursorPos((int)h.X,(int)h.Y); await Task.Delay(250);
                Check("native opaque character receives pointer", GetAncestor(WindowFromPoint(new Native.POINT { X=(int)h.X,Y=(int)h.Y }),2) == hwnd);
            }
            pet.Engine.Paused=false;
            await CheckTouchMotion(pet, hwnd);
            await Task.Delay(1350);
            await CheckStartle(pet, output);
            PlaceForInput(pet);
            pet.Engine.Paused=true;
            pet.Engine.Force(ActionKind.Idle);
            pet.UpdateVisual();
            await Task.Delay(85);
            head=FindZone(pet,BodyZone.Head);
            var foreground=Native.GetForegroundWindow();
            bool reachedHead = head is { } actualHead && MoveToPet(actualHead, hwnd);
            Check("real head touch target is visible and hit-testable", reachedHead);
            pet.Engine.Paused=false;
            if (reachedHead)
            {
                mouse_event(2,0,0,0,UIntPtr.Zero);await Task.Delay(450);
                Check("real mouse hold starts headpet",pet.Engine.Action==ActionKind.Pet&&pet.Engine.IsTouching);
                Check("pet interaction does not steal foreground",Native.GetForegroundWindow()==foreground);
                mouse_event(4,0,0,0,UIntPtr.Zero);await Task.Delay(80);
                Check("real mouse release ends pet reaction",!pet.Engine.IsTouching);
            }
            pet.Engine.BeginTouch(BodyZone.Head); await Task.Delay(100);
            SaveWindow(pet,Path.Combine(output,"pet-headpat.png"));
            pet.Engine.EndTouch();
            await CheckTickle(pet, hwnd, output);
            await CheckTrip(pet, hwnd, output);
            pet.Engine.BeginDrag(); pet.Engine.DragTo(pet.Engine.Position+new Vec(-40,-100)); await Task.Delay(100);
            Check("drag has suspended action",pet.Engine.Action==ActionKind.Dragged);
            SaveWindow(pet,Path.Combine(output,"pet-drag.png")); pet.Engine.EndDrag(); await Task.Delay(100);
            Check("release begins landing",pet.Engine.Action==ActionKind.Land);
            pet.Engine.Force(ActionKind.Idle);pet.UpdateVisual();body=FindZone(pet,BodyZone.Body);
            if(body is {} actualBody)
            {
                SetCursorPos((int)actualBody.X,(int)actualBody.Y);await Task.Delay(140);mouse_event(2,0,0,0,UIntPtr.Zero);await Task.Delay(60);
                SetCursorPos((int)actualBody.X-90,(int)actualBody.Y-70);await Task.Delay(140);
                Check("real mouse movement grabs clothes",pet.Engine.Action==ActionKind.Dragged);
                mouse_event(4,0,0,0,UIntPtr.Zero);await Task.Delay(70);
                Check("real drag release lands",pet.Engine.Action==ActionKind.Land);
            }
            await CheckDragOverFloatingWindow(pet, hwnd);
            await CheckDragShake(pet, hwnd, output);
            await CheckAbortedDock(pet, hwnd);
            await CheckDocking(pet, hwnd, output);
            foreach(var side in new[]{EdgeSide.Left,EdgeSide.Right,EdgeSide.Bottom})
            {
                pet.Engine.BeginPeek(side); await Task.Delay(1800);
                Check($"{side} peek reveals only part",pet.Engine.Reveal>.4 && pet.Engine.Reveal<.6);
                SaveWindow(pet,Path.Combine(output,$"peek-{side}.png"));
            }
            pet.RestoreHome(); await Task.Delay(100);
            Check("home cancels edge", !pet.Engine.IsAtEdge && pet.Engine.Reveal==1);
            pet.ToggleHidden(); Check("hide works",!pet.IsVisible); pet.RestoreHome(); Check("restore works",pet.IsVisible);
            pet.Engine.Paused=true; double time=pet.Engine.Time; await Task.Delay(250); Check("pause freezes simulation",pet.Engine.Time==time); pet.Engine.Paused=false;
            pet.SaveSettings(); Check("settings persisted",File.Exists(pet.Store.FilePath));
            pet.Engine.Feed(false);pet.Settings.Bubbles=false;pet.ApplySettings();pet.UpdateVisual();Check("bubbles off hides actual rendered bubble",!pet.View.ShowBubble);
            pet.Settings.Bubbles=true;pet.ApplySettings();pet.UpdateVisual();Check("bubbles on restores actual rendered bubble",pet.View.ShowBubble);
            await CheckClimbing(pet, hwnd, output);
            await CheckOutfitLadders(pet, output);
            await CheckDescentAtTaskbar(pet, output);
            await CheckDailyAnimations(pet, hwnd, output);
            await CheckMenus(pet, hwnd, output);
            WriteIntegrationReport(output, hwnd, "full");
        }
        catch(Exception ex){ File.WriteAllText(Path.Combine(output,"integration-error.txt"),ex.ToString()); }
        finally { mouse_event(4 | 16,0,0,0,UIntPtr.Zero);SetCursorPos((int)originalCursor.X,(int)originalCursor.Y); pet.Close(); }
    }

    public static async Task MenuIntegration(PetWindow pet, string output)
    {
        Directory.CreateDirectory(output);
        var cursor = Native.Cursor;
        var hwnd = new WindowInteropHelper(pet).Handle;
        try
        {
            pet.Settings.HideOnFullscreen = false;
            pet.Settings.Scale = 1;
            pet.Settings.Topmost = true;
            pet.ApplySettings();
            pet.Engine.Paused = true;
            await Task.Delay(250);
            await CheckMenus(pet, hwnd, output, checkSettings: false);
            WriteIntegrationReport(output, hwnd, "menu");
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(output, "integration-error.txt"), ex.ToString());
        }
        finally
        {
            pet.QuickMenu?.Dismiss();
            mouse_event(4 | 16, 0, 0, 0, UIntPtr.Zero);
            SetCursorPos((int)cursor.X, (int)cursor.Y);
            pet.Close();
        }
    }

    private static void WriteIntegrationReport(string output, IntPtr hwnd, string scope)
    {
        File.WriteAllText(Path.Combine(output, "windows-integration.json"), JsonSerializer.Serialize(new
        {
            scope, checks = Results,
            screens = System.Windows.Forms.Screen.AllScreens.Select(s => new { s.DeviceName, s.Bounds.Width, s.Bounds.Height }),
            dpi = Native.GetDpiForWindow(hwnd)
        }, SettingsStore.JsonOptions));
    }

    private static async Task CheckTouchMotion(PetWindow pet, IntPtr hwnd)
    {
        foreach (var zone in new[] { BodyZone.Head, BodyZone.Waist })
        {
            PlaceForInput(pet);
            await Task.Delay(70);
            if (FindZone(pet, zone) is not { } grip)
            {
                Check($"find a real {zone} pixel for motion during touch", false);
                continue;
            }
            int y = (int)grip.Y;
            double reach = pet.Engine.CharacterHeight * 1.4;
            SetCursorPos((int)(grip.X - reach), y);
            await Task.Delay(85);
            for (int step = 1; step <= 12; step++)
            {
                SetCursorPos((int)(grip.X - reach * (12 - step) / 12), y);
                await Task.Delay(39);
            }
            grip = FindZone(pet, zone) ?? grip;
            y = (int)grip.Y;
            SetCursorPos((int)grip.X, y);
            await Task.Delay(70);
            if (!MoveToPet(grip, hwnd))
            {
                Check($"reach a real {zone} pixel for motion during touch ({pet.Engine.Action}, {pet.HitAt(grip)})", false);
                continue;
            }

            double pressedAt = pet.Engine.Time;
            mouse_event(2, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(60);
            double wiggle = pet.Engine.CharacterHeight * 34 / 220;
            for (int step = 0; step < 7; step++)
            {
                SetCursorPos((int)(grip.X + (step % 2 == 0 ? -wiggle : wiggle)), y);
                await Task.Delay(49);
            }
            Check($"fast real cursor motion preserves a held {zone} reaction",
                pet.Engine.IsTouching && pet.Engine.Action == (zone == BodyZone.Head ? ActionKind.Pet : ActionKind.Tickle));
            mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            SetCursorPos((int)(grip.X - reach), y);
            await Task.Delay(95);
            SetCursorPos((int)grip.X, y);
            await Task.Delay(140);
            Check($"real {zone} release protects the reaction from a fast return",
                !pet.Engine.IsTouching &&
                !pet.Engine.Events.Any(e => e.At >= pressedAt && e.Action is ActionKind.Backstep or ActionKind.Surprised));
        }
    }

    private static async Task CheckStartle(PetWindow pet, string output)
    {
        PlaceForInput(pet);
        var position = pet.Engine.Position;
        int y = (int)(position.Y - pet.Engine.CharacterHeight * .52);
        SetCursorPos((int)(position.X - pet.Engine.CharacterHeight * 1.3), y);
        await Task.Delay(160);
        SetCursorPos((int)(position.X - 48), y);
        await Task.Delay(450);
        Check("rapid real cursor approach first retreats using the left-facing recoil cels", pet.Engine.Action == ActionKind.Backstep &&
            pet.Engine.Facing == -1 && pet.Engine.Position.X > position.X + 12 &&
            pet.View.Frame?.Id.StartsWith("backstep-left.", StringComparison.Ordinal) == true);
        SaveWindow(pet, Path.Combine(output, "startle-backstep.png"));
        await Task.Delay(650);
        Check("real startle then holds the original surprised pose",
            pet.Engine.Action == ActionKind.Surprised && pet.View.Frame?.Id == "touch.7");
        SaveWindow(pet, Path.Combine(output, "startle-surprised.png"));
    }

    private static void PlaceForInput(PetWindow pet)
    {
        var area = pet.Engine.Area;
        pet.Engine.Force(ActionKind.Idle);
        pet.Engine.SetPosition(new Vec(area.Left + area.Width * .5, area.Bottom - 160));
        pet.UpdateVisual();
    }

    private static async Task CheckTickle(PetWindow pet, IntPtr hwnd, string output)
    {
        PlaceForInput(pet);
        await Task.Delay(80);
        var waist = FindZone(pet, BodyZone.Waist);
        bool reached = waist is { } point && MoveToPet(point, hwnd);
        Check("real mouse reaches a waist pixel", reached);
        if (!reached) return;

        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(35);
        mouse_event(4, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(130);
        Check("short real waist click plays an existing laugh frame", pet.Engine.Action == ActionKind.Tickle &&
            pet.View.Frame?.Id.StartsWith("touch.", StringComparison.Ordinal) == true);
        SaveWindow(pet, Path.Combine(output, "tickle-click.png"));

        await Task.Delay(560);
        var openWaist = FindZone(pet, BodyZone.Waist);
        bool repeat = pet.Engine.Action == ActionKind.TickleRecover && openWaist is { } retryPoint && MoveToPet(retryPoint, hwnd);
        Check("a short real tickle leaves an exposed waist", repeat);
        if (repeat)
        {
            mouse_event(2, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(35);
            mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(100);
            Check("a second real click tickles again with original laugh art", pet.Engine.Action == ActionKind.Tickle &&
                pet.Engine.ReactionVariant == 1 && pet.View.Frame?.Id.StartsWith("touch.", StringComparison.Ordinal) == true);
            SaveWindow(pet, Path.Combine(output, "tickle-again.png"));
            await Task.Delay(1080);
            Check("repeated tickle leads to a visible crossed-arm guard", pet.Engine.IsGuardingWaist &&
                pet.View.Frame?.Id is "tickle-guard.1" or "tickle-guard.2" or "tickle-guard.3");
            SaveWindow(pet, Path.Combine(output, "tickle-guard.png"));
            var shieldedWaist = FindZone(pet, BodyZone.Waist);
            bool guardedClick = shieldedWaist is { } guardedPoint && MoveToPet(guardedPoint, hwnd);
            if (guardedClick)
            {
                mouse_event(2, 0, 0, 0, UIntPtr.Zero);
                await Task.Delay(35);
                mouse_event(4, 0, 0, 0, UIntPtr.Zero);
                await Task.Delay(100);
            }
            Check("real waist click during the guard is blocked", guardedClick && pet.Engine.IsGuardingWaist && !pet.Engine.IsTouching);
        }

        PlaceForInput(pet);
        await Task.Delay(80);
        waist = FindZone(pet, BodyZone.Waist);
        reached = waist is { } holdPoint && MoveToPet(holdPoint, hwnd);
        Check("real waist hold can start", reached);
        if (!reached) return;
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(900);
        Check("held tickle stays active through pose changes", pet.Engine.Action == ActionKind.Tickle &&
            pet.Engine.IsTouching && pet.Engine.TouchAge > .7);
        SaveWindow(pet, Path.Combine(output, "tickle-hold.png"));
        for (int i = 0; i < 107 && pet.Engine.Action == ActionKind.Tickle; i++)
            await Task.Delay(33);
        int facing = pet.Engine.Facing;
        string prefix = facing < 0 ? "tickle-flee-left." : "tickle-flee-right.";
        bool fleeing = pet.Engine.Action == ActionKind.TickleFlee && !pet.Engine.IsTouching;
        Check("sustained real tickle starts the dedicated escape", fleeing &&
            pet.View.Frame?.Id.StartsWith(prefix, StringComparison.Ordinal) == true);
        mouse_event(4, 0, 0, 0, UIntPtr.Zero);
        if (!fleeing) return;
        var start = pet.Engine.Position;
        var cels = new HashSet<string>();
        for (int i = 0; i < 22 && pet.Engine.Action == ActionKind.TickleFlee; i++)
        {
            if (pet.View.Frame is { } frame && frame.Id.StartsWith(prefix, StringComparison.Ordinal) && cels.Add(frame.Id))
                SaveWindow(pet,Path.Combine(output,$"{frame.Id}.png"));
            if (cels.Count==4) break;
            await Task.Delay(32);
        }
        Check("escape plays all four matching direction cels and keeps moving after release",
            cels.Count==4 && (pet.Engine.Position.X-start.X)*facing>12);
        for (int tries=0; tries<70 && pet.Engine.Action==ActionKind.TickleFlee; tries++)
            await Task.Delay(39);
        await CheckPanting(pet,output,"tickle-flee");
    }

    private static async Task CheckDailyAnimations(PetWindow pet, IntPtr hwnd, string output)
    {
        var checks = new[]
        {
            (ActionKind.Tidy, "tidy-uniform."),
            (ActionKind.UseComputer, "computer."),
            (ActionKind.UsePhone, "phone.")
        };
        foreach (var (action,prefix) in checks)
        {
            PlaceForInput(pet);
            var area=pet.Engine.Area;
            SetCursorPos((int)(area.Left+24),(int)(area.Top+24));
            await Task.Delay(75);
            pet.Engine.Force(action);
            pet.UpdateVisual();
            // Give the retained WPF visual a render pass before capturing cel zero.
            await Task.Delay(48);
            var start=pet.Engine.Position;
            var frames=new HashSet<string>();
            for (int i=0;i<76 && pet.Engine.Action==action;i++)
            {
                if (pet.View.Frame is { } frame && frame.Id.StartsWith(prefix,StringComparison.Ordinal) && frames.Add(frame.Id))
                    SaveWindow(pet,Path.Combine(output,$"{frame.Id}.png"));
                if (frames.Count==6) break;
                await Task.Delay(31);
            }
            Check($"{action} plays all six cels at a stable desktop position",
                frames.Count==6 && pet.Engine.Position==start);
            if (action==ActionKind.UseComputer && pet.View.Frame is { } computer)
            {
                pet.Engine.Paused=true;
                var prop=ComputerPropPoint(pet,computer);
                bool passes=false;
                if (prop is { } at)
                {
                    SetCursorPos((int)at.X,(int)at.Y);
                    pet.UpdateVisual();
                    passes=pet.HitAt(at)==BodyZone.None && TopWindowAt(at)!=hwnd;
                }
                var head=FindZone(pet,BodyZone.Head);
                bool reachesHead=false;
                if (head is { } point)
                {
                    SetCursorPos((int)point.X,(int)point.Y);
                    pet.UpdateVisual();
                    reachesHead=TopWindowAt(point)==hwnd;
                }
                Check("opaque computer furniture passes mouse input while the head stays interactive",
                    passes && reachesHead);
                pet.Engine.Paused=false;
            }
        }
    }

    private static Vec? ComputerPropPoint(PetWindow pet, SpriteFrame frame)
    {
        var bounds=frame.OpaqueBounds;
        var draw=pet.View.FrameRect;
        int width=frame.PixelWidth, height=frame.PixelHeight;
        for (int y=(int)(bounds.Top+bounds.Height*.59); y<bounds.Top+bounds.Height*.78; y++)
        for (int x=(int)(bounds.Left+4); x<bounds.Left+bounds.Width*.30; x++)
        {
            if (!frame.IsHitPixel(x-2,y) || !frame.IsHitPixel(x+2,y) || !frame.IsHitPixel(x,y)) continue;
            return LocalToScreen(pet,new Point(draw.X+(x+.5)*draw.Width/width,draw.Y+(y+.5)*draw.Height/height));
        }
        return null;
    }

    private static async Task CheckTrip(PetWindow pet, IntPtr hwnd, string output)
    {
        foreach (var (action,facing,side) in new[] { (ActionKind.Walk,-1,"left"), (ActionKind.Run,1,"right") })
        {
            PlaceForInput(pet);
            for (int attempt=0;attempt<16;attempt++)
            {
                pet.Engine.Force(action);
                pet.UpdateVisual();
                await Task.Delay(80);
                if (pet.Engine.Action==action && pet.Engine.Facing==facing) break;
            }
            bool heading = pet.Engine.Action==action && pet.Engine.Facing==facing;
            var zone = pet.View.TripZone;
            // Choose the gap or padding around the actual boots, within the enlarged region.
            var point = LocalToScreen(pet, new Point(zone.Left + zone.Width / 2, zone.Bottom - 3));
            bool reached = heading && !zone.IsEmpty && MoveToPet(point, hwnd);
            Check($"{side} {action} foot margin receives real Windows mouse input", reached);
            if (!reached) continue;
            mouse_event(2, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(40);
            mouse_event(4, 0, 0, 0, UIntPtr.Zero);

            string prefix=facing<0?"fall.":"fall-right.";
            var stages=new HashSet<ActionKind>();
            var fallCels=new HashSet<string>();
            var brushCels = new HashSet<string>();
            bool keptFacing=true;
            for (int sample=0;sample<155;sample++)
            {
                var phase=pet.Engine.Action;
                if (!pet.Engine.IsFallen && phase!=ActionKind.BrushOff) break;
                stages.Add(phase);
                keptFacing &= pet.Engine.Facing==facing;
                if (pet.View.Frame is { } frame)
                {
                    bool firstAppearance=phase==ActionKind.BrushOff
                        ? brushCels.Add(frame.Id)
                        : frame.Id.StartsWith(prefix,StringComparison.Ordinal) && fallCels.Add(frame.Id);
                    if (firstAppearance)
                        SaveWindow(pet,Path.Combine(output,$"trip-{side}-{frame.Id}.png"));
                }
                if (brushCels.Count>=4) break;
                await Task.Delay(55);
            }
            Check($"real {side} foot click plays stumble, fall, reaction and recovery",
                stages.Contains(ActionKind.Stumble) && stages.Contains(ActionKind.Fall) &&
                (stages.Contains(ActionKind.Sad) || stages.Contains(ActionKind.Angry)) && stages.Contains(ActionKind.Recover));
            Check($"real {side} trip keeps its direction and shows all six matching cels",
                keptFacing && fallCels.SetEquals(Enumerable.Range(0,6).Select(index=>prefix+index)));
            Check($"real {side} trip plays the four pout and pat cels", brushCels.Count == 4 &&
                brushCels.All(id => id.StartsWith("trip-tidy.", StringComparison.Ordinal)));
        }
        var catalog=pet.Catalog;
        Check("right trip resolves both fall variants and both fallen expressions",
            catalog.Get(ActionKind.Fall,.5,1,0).Id=="fall-right.2" &&
            catalog.Get(ActionKind.Fall,.5,1,1).Id=="fall-right.3" &&
            catalog.Get(ActionKind.Sad,.3,1,fallen:true).Id=="fall-right.3" &&
            catalog.Get(ActionKind.Angry,.3,1,fallen:true).Id=="fall-right.3");
    }

    private static async Task CheckDragOverFloatingWindow(PetWindow pet, IntPtr hwnd)
    {
        bool originalTopmost = pet.Settings.Topmost;
        var brush = new SolidColorBrush(Color.FromRgb(66, 90, 125));
        var floating = FixtureWindow(brush, topmost: true);
        try
        {
            pet.Settings.Topmost = false;
            pet.ApplySettings();
            PlaceForInput(pet);
            await Task.Delay(80);
            if (FindZone(pet, BodyZone.Body) is not { } grip || !MoveToPet(grip, hwnd))
            {
                Check("floating window scenario starts from real clothes drag", false);
                return;
            }
            var area = pet.Engine.Area;
            int shift = (int)Math.Min(390, area.Width * .23);
            var fixture = PlaceFixture(floating, (int)grip.X + shift - 110, (int)grip.Y - 195, 260, 370);
            var foreground = Native.GetForegroundWindow();
            mouse_event(2, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(55);
            SetCursorPos((int)grip.X + 70, (int)grip.Y);
            await Task.Delay(110);
            SetCursorPos((int)grip.X + shift, (int)grip.Y);
            await Task.Delay(170);
            Native.SetWindowPos(fixture, Native.TopmostWindow, 0, 0, 0, 0, Native.NoSize | Native.NoMove | Native.NoActivate);
            await Task.Delay(220);
            var overlap = FindZone(pet, BodyZone.Head);
            Check("held pet is above a real topmost floating window that raises itself again",
                pet.Engine.Action == ActionKind.Dragged && pet.Topmost &&
                overlap is { } point && TopWindowAt(point) == hwnd);
            Check("temporary drag elevation preserves the foreground window", Native.GetForegroundWindow() == foreground);
            mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(180);
            Check("releasing drag restores the user's disabled topmost setting",
                pet.Engine.Action == ActionKind.Land && !pet.Topmost && !pet.Settings.Topmost &&
                overlap is { } released && TopWindowAt(released) == fixture);
        }
        finally
        {
            mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            floating.Close();
            pet.Settings.Topmost = originalTopmost;
            pet.ApplySettings();
        }
    }

    private static async Task CheckDragShake(PetWindow pet, IntPtr hwnd, string output)
    {
        PlaceForInput(pet);
        await Task.Delay(80);
        var body = FindZone(pet, BodyZone.Body);
        if (body is not { } grip || !MoveToPet(grip, hwnd))
        {
            Check("shake test starts from a real drag", false);
            return;
        }
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(55);
        for (int step = 1; step <= 3; step++)
        {
            SetCursorPos((int)grip.X + step * 58, (int)grip.Y);
            await Task.Delay(70);
        }
        Check("fast straight real drag stays steady", pet.Engine.Action == ActionKind.Dragged && !pet.Engine.IsDizzy);
        for (int step = 0; step < 7; step++)
        {
            SetCursorPos((int)grip.X + (step % 2 == 0 ? -95 : 95), (int)grip.Y);
            await Task.Delay(70);
        }
        Check("rapid real drag reversals show a dedicated spiral-eye lift cel",
            pet.Engine.Action == ActionKind.Dragged && pet.Engine.IsDizzy && pet.View.DizzyOpacity > 0 &&
            pet.View.Frame?.Id.StartsWith("dizzy-lift.", StringComparison.Ordinal) == true);
        SaveWindow(pet, Path.Combine(output, "pet-dizzy.png"));
        mouse_event(4, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(110);
        Check("shaken drag release starts stagger with gold stars", pet.Engine.Action == ActionKind.Dizzy &&
            pet.View.DizzyOpacity > 0 && pet.View.Frame?.Id.StartsWith("dizzy-ground.", StringComparison.Ordinal) == true);
        var stagger = new HashSet<string>();
        for (int sample = 0; sample < 12; sample++)
        {
            if (pet.View.Frame is { } frame && stagger.Add(frame.Id))
                SaveWindow(pet, Path.Combine(output, $"stagger-{frame.Id}.png"));
            await Task.Delay(95);
        }
        Check("released stagger animates four separate standing poses", stagger.Count == 4);
        for (int tries = 0; tries < 40 && pet.Engine.Action == ActionKind.Dizzy; tries++)
            await Task.Delay(55);
        await CheckPanting(pet,output,"stagger");
    }

    private static async Task CheckPanting(PetWindow pet,string output,string source)
    {
        var standing = pet.Engine.Position;
        var panting = new HashSet<string>();
        bool stayed = pet.Engine.Action == ActionKind.CatchBreath;
        if (stayed) await Task.Delay(48);
        for (int sample=0;sample<49 && pet.Engine.Action==ActionKind.CatchBreath;sample++)
        {
            stayed &= pet.Engine.Position == standing && pet.View.DizzyOpacity == 0;
            if (pet.View.Frame is { } frame && panting.Add(frame.Id))
                SaveWindow(pet, Path.Combine(output, $"{source}-panting-{frame.Id}.png"));
            await Task.Delay(65);
        }
        Check($"{source} is followed by four stationary panting cels without dizzy stars", stayed &&
            panting.Count == 4 && panting.All(id => id.StartsWith("dizzy-breath.", StringComparison.Ordinal)));
        Check($"panting after {source} returns to idle", pet.Engine.Action == ActionKind.Idle && pet.Engine.Position == standing);
    }

    private static async Task CheckAbortedDock(PetWindow pet, IntPtr hwnd)
    {
        PlaceForInput(pet);
        await Task.Delay(80);
        if (FindZone(pet, BodyZone.Body) is not { } grip || !MoveToPet(grip, hwnd))
        {
            Check("withdrawn snap preview starts with a real drag", false);
            return;
        }
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(55);
        var area = pet.Engine.Area;
        SetCursorPos((int)area.Left + 4, (int)grip.Y);
        await Task.Delay(110);
        int justOutsideDropBand = (int)(area.Left + 30 * Native.GetDpiForWindow(hwnd) / 96.0);
        SetCursorPos(justOutsideDropBand, (int)grip.Y);
        await Task.Delay(110);
        Check("held edge preview stays steady while retreating within its margin",
            pet.Engine.Action==ActionKind.Dragged &&
            pet.Engine.Position.X==area.Left+pet.Engine.CharacterHeight*.25);
        mouse_event(4, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(125);
        Check("release outside the edge band lands even after a snap preview",
            pet.Engine.Action==ActionKind.Land && !pet.Engine.IsDocked);
    }

    private static async Task CheckDocking(PetWindow pet, IntPtr hwnd, string output)
    {
        foreach (var side in new[] { EdgeSide.Left, EdgeSide.Right, EdgeSide.Bottom })
        {
            PlaceForInput(pet);
            await Task.Delay(80);
            var body = FindZone(pet, BodyZone.Body);
            bool reached = body is { } point && MoveToPet(point, hwnd);
            Check($"{side} docking starts from a real drag grip", reached);
            if (!reached || body is not { } grip) continue;
            mouse_event(2, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(55);
            var area = pet.Engine.Area;
            var edge = side switch
            {
                EdgeSide.Left => new Vec(area.Left + 3, grip.Y),
                EdgeSide.Right => new Vec(area.Right - 4, grip.Y),
                _ => new Vec(grip.X, area.Bottom - 3)
            };
            SetCursorPos((int)edge.X, (int)edge.Y);
            await Task.Delay(110);
            bool preview = side switch
            {
                EdgeSide.Left => pet.Engine.Position.X < area.Left + pet.Engine.CharacterHeight * .3,
                EdgeSide.Right => pet.Engine.Position.X > area.Right - pet.Engine.CharacterHeight * .3,
                _ => Math.Abs(pet.Engine.Position.Y - area.Bottom) < 10
            };
            Check($"{side} edge attracts the held character", pet.Engine.Action == ActionKind.Dragged && preview);
            mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(110);
            Check($"real drop at {side} docks and peeks", pet.Engine.IsDocked && pet.Engine.PeekSide == side &&
                pet.Engine.Action == ActionKind.EdgePeek);
            SaveWindow(pet, Path.Combine(output, $"dock-{side.ToString().ToLowerInvariant()}.png"));
            await CheckDockGreeting(pet, hwnd, side, output);
        }
    }

    private static async Task CheckDockGreeting(PetWindow pet, IntPtr hwnd, EdgeSide side, string output)
    {
        var area = pet.Engine.Area;
        var idleFrame = pet.View.Frame?.Id;
        var position = pet.Engine.Position;
        SetCursorPos((int)(area.Left + area.Width * .5), (int)(area.Top + area.Height * .45));
        await Task.Delay(140);
        var head = FindZone(pet, BodyZone.Head);
        bool reached = head is { } point && MoveToPet(point, hwnd);
        Check($"{side} stationary peek still exposes a clickable head", reached);
        if (!reached) return;

        double before = pet.Engine.Time;
        await Task.Delay(645);
        string wavePrefix = side == EdgeSide.Bottom ? "dock-bottom-greet." : "dock-sides.";
        Check($"{side} real hover greets without leaving the edge", pet.Engine.Action == ActionKind.DockWave &&
            pet.Engine.IsDocked && pet.Engine.Position == position &&
            pet.View.Frame?.Id.StartsWith(wavePrefix, StringComparison.Ordinal) == true);
        SaveWindow(pet, Path.Combine(output, $"dock-wave-{side}.png"));
        await Task.Delay(1670);
        int waves = pet.Engine.Events.Count(e => e.At >= before && e.Action == ActionKind.DockWave);
        Check($"{side} continuous hover plays once and settles", waves == 1 && pet.Engine.IsDocked &&
            pet.Engine.Action == ActionKind.EdgePeek && pet.View.Frame?.Id == idleFrame && pet.Engine.Position == position);
        if (side == EdgeSide.Bottom)
        {
            SetCursorPos((int)(area.Left + area.Width * .5), (int)(area.Top + area.Height * .45));
            await Task.Delay(100);
            if (head is { } lastHead) MoveToPet(lastHead, hwnd);
            await Task.Delay(515);
            Check("bottom greeting rearms after the pointer leaves and returns",
                pet.Engine.Action == ActionKind.DockWave && pet.Engine.Events.Count(e => e.At >= before && e.Action == ActionKind.DockWave) == 2);
        }
        var currentHead = FindZone(pet, BodyZone.Head);
        if (currentHead is { } hit && MoveToPet(hit, hwnd))
        {
            mouse_event(2, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(45);
            mouse_event(4, 0, 0, 0, UIntPtr.Zero);
        }
        await Task.Delay(100);
        Check($"{side} real click begins emerging", pet.Engine.Action == ActionKind.EdgeReturn && !pet.Engine.IsDocked);
        await Task.Delay(1300);
        Check($"{side} emergence finishes back inside the desktop", !pet.Engine.IsAtEdge && pet.Engine.Reveal == 1);
    }

    private static async Task CheckClimbing(PetWindow pet, IntPtr hwnd, string output)
    {
        pet.RestoreHome();
        bool bubbles = pet.Settings.Bubbles;
        pet.Settings.Bubbles = false;
        foreach (var action in new[] { ActionKind.ClimbUp, ActionKind.ClimbDown })
        {
            var start = pet.Engine.Position;
            pet.Engine.Force(action);
            await Task.Delay(230);
            var ladder = pet.Ladder;
            bool initial = ladder is { IsVisible: true };
            Native.RECT first = default;
            if (initial && ladder is not null) Native.GetWindowRect(ladder.Handle, out first);
            var prefix = action == ActionKind.ClimbUp ? "climb-up." : "climb-down.";
            var climbFrames = new HashSet<string>();
            for (int sample = 0; sample < 20; sample++)
            {
                if (pet.View.Frame is { } frame && frame.Id.StartsWith(prefix, StringComparison.Ordinal) &&
                    climbFrames.Add(frame.Id) && ladder is not null)
                    SaveClimb(pet, ladder, Path.Combine(output, $"{frame.Id}.png"));
                await Task.Delay(55);
            }
            Native.RECT next = default;
            if (initial && ladder is not null) Native.GetWindowRect(ladder.Handle, out next);
            int direction = action == ActionKind.ClimbUp ? -1 : 1;
            Check($"{action} moves vertically and plays all four stepping poses", pet.Engine.Action == action &&
                pet.Engine.Position.X == start.X && (pet.Engine.Position.Y - start.Y) * direction > 16 &&
                climbFrames.Count == 4);
            var rung = ladder?.RungProbe ?? default;
            SetCursorPos(rung.X, rung.Y);
            var hit = GetAncestor(WindowFromPoint(rung), 2);
            Check($"{action} uses a stationary ladder with pointer pass-through", initial &&
                next.Left == first.Left && next.Top == first.Top && next.Bottom == first.Bottom &&
                ladder is not null && hit != ladder.Handle && hit != hwnd);
            if (initial && ladder is not null) SaveClimb(pet, ladder, Path.Combine(output, $"{action}.png"));
            await Task.Delay((int)(Math.Max(0, pet.Engine.Duration - pet.Engine.ActionTime) * 1000) + 180);
            Check($"{action} finishes at a different height and removes the ladder", !pet.Engine.IsClimbing &&
                (pet.Engine.Position.Y - start.Y) * direction > 60 && pet.Ladder is { IsVisible: false });
        }
        pet.Settings.Bubbles = bubbles;
    }

    private static async Task CheckOutfitLadders(PetWindow pet, string output)
    {
        string initial = pet.Settings.OutfitId;
        string[] outfits = pet.Wardrobe.Available.Select(outfit => outfit.Id).ToArray();
        pet.RestoreHome();
        pet.Engine.Force(ActionKind.ClimbUp);
        pet.Engine.Paused = true;
        pet.UpdateVisual();
        var motion = MotionState(pet);
        var content = pet.Ladder;
        if (content is null)
        {
            Check("climbing starts the themed ladder window", false);
            pet.RestoreHome();
            return;
        }
        var probe = content.RungProbe;
        foreach (string id in outfits)
        {
            bool changed = pet.ChangeOutfit(id, pet.Wardrobe.TryOpen(id)) is null;
            Check($"{id}: correct ladder appears without moving the rungs or character", changed &&
                pet.Ladder == content && content.IsVisible && content.DisplayedOutfit == id &&
                MotionState(pet) == motion && content.RungProbe.X == probe.X && content.RungProbe.Y == probe.Y);
            if (content.IsVisible)
            {
                await pet.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                SaveClimb(pet, content, Path.Combine(output, $"ladder-{id}.png"));
            }
        }
        pet.ChangeOutfit(initial, pet.Wardrobe.TryOpen(initial));
        pet.RestoreHome();
    }

    private static void SaveClimb(PetWindow pet, LadderWindow ladder, string file)
    {
        var sprite = pet.View.PointToScreen(new Point(0, 0));
        Native.GetWindowRect(ladder.Handle, out var rails);
        Native.GetWindowRect(new WindowInteropHelper(pet).Handle, out var spriteWindow);
        int top = Math.Min(rails.Top, spriteWindow.Top);
        int bottom = Math.Max(rails.Bottom, spriteWindow.Bottom);
        int left = (int)sprite.X;
        int width = spriteWindow.Right - spriteWindow.Left;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.GhostWhite, null, new Rect(0, 0, width, bottom - top));
            var surface = (FrameworkElement)ladder.Content;
            dc.DrawRectangle(FullVisual(surface), null,
                new Rect(rails.Left - left, rails.Top - top, rails.Right - rails.Left, rails.Bottom - rails.Top));
            dc.DrawRectangle(FullVisual(pet.View), null,
                new Rect(0, sprite.Y - top, width, spriteWindow.Bottom - spriteWindow.Top));
        }
        SaveVisual(visual, width, bottom - top, file);
    }

    private static async Task CheckDescentAtTaskbar(PetWindow pet, string output)
    {
        double originalScale = pet.Settings.Scale;
        bool originalBubbles = pet.Settings.Bubbles;
        pet.Settings.Scale = 1.75;
        pet.Settings.Bubbles = false;
        pet.ApplySettings();
        var area = pet.Engine.Area;
        double height = pet.Engine.CharacterHeight;
        pet.Engine.SetPosition(new Vec(area.Left + area.Width * .5, area.Bottom - 6 - height * 76 / 220));
        pet.Engine.Force(ActionKind.ClimbDown);
        await Task.Delay(55);
        var frames = new HashSet<string>();
        double nearest = double.PositiveInfinity;
        for (int tries = 0; tries < 38 && pet.Engine.IsClimbing; tries++)
        {
            if (pet.View.Frame is { } frame && frame.Id.StartsWith("climb-down.", StringComparison.Ordinal))
            {
                frames.Add(frame.Id);
                var rect = pet.View.FrameRect;
                double sole = rect.Top + frame.OpaqueBounds.Bottom * rect.Height / frame.PixelHeight;
                var bottom = pet.View.PointToScreen(new Point(240, sole));
                double clearance = area.Bottom - bottom.Y;
                if (clearance < nearest)
                {
                    nearest = clearance;
                    var screen = pet.CurrentScreen.Bounds;
                    int top = Math.Max(screen.Top, (int)(bottom.Y - height * .55));
                    using var shot = CaptureArea((int)(bottom.X - height * .4), top, (int)(height * .8), screen.Bottom - top);
                    shot.Save(Path.Combine(output, "descent-at-taskbar.png"));
                }
            }
            await Task.Delay(36);
        }
        Check("enlarged descending boots stay clear of the taskbar in all four cels",
            frames.Count == 4 && nearest is >= 0 and < 60 && !pet.Engine.IsClimbing);
        pet.Settings.Scale = originalScale;
        pet.Settings.Bubbles = originalBubbles;
        pet.ApplySettings();
    }

    private static VisualBrush FullVisual(FrameworkElement element) => new(element)
    {
        ViewboxUnits = BrushMappingMode.Absolute,
        Viewbox = new Rect(0, 0, element.ActualWidth, element.ActualHeight),
        Stretch = Stretch.Fill
    };

    private static async Task CheckMenus(PetWindow pet, IntPtr hwnd, string output, bool checkSettings = true)
    {
        PlaceForInput(pet);
        pet.Settings.Theme = ThemePreference.Dark;
        pet.ApplySettings();
        await Task.Delay(80);
        var head = FindZone(pet, BodyZone.Head);
        if (head is { } point && MoveToPet(point, hwnd))
        {
            mouse_event(8, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(40);
            mouse_event(16, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(250);
        }
        var menu = pet.QuickMenu;
        Check("real pet right-click opens dark Fluent menu", menu is { IsVisible: true } &&
            menu.Resources.MergedDictionaries.Any(d => d.Source?.OriginalString.Contains("Fluent.Dark.xaml") == true));
        if (menu is { IsVisible: true })
        {
            SaveOnScreen(menu, Path.Combine(output, "menu-dark.png"));
            var opacities = new HashSet<byte>();
            foreach (var (preset, material) in new[]
            {
                (BackdropPreference.Blur, 3), (BackdropPreference.Acrylic, 3),
                (BackdropPreference.Mica, 2), (BackdropPreference.MicaAlt, 4)
            })
            {
                pet.Settings.Backdrop = preset;
                pet.ApplySettings();
                await Task.Delay(155);
                Check($"open menu adopts {preset} immediately", menu.IsVisible && menu.NativeMaterial == material);
                opacities.Add(menu.SurfaceAlpha);
                SaveOnScreen(menu, Path.Combine(output, $"menu-{preset}.png"));
            }
            Check("Blur and Acrylic have distinct menu surface tints", opacities.Count == 3);
            await CheckMenuNavigation(menu, pet.Engine.Area, output);
            var area = pet.Engine.Area;
            SetCursorPos((int)area.Left + 24, (int)area.Top + 24);
            await Task.Delay(45);
            mouse_event(2, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(40);
            mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(200);
            Check("real click outside dismisses the menu", !pet.MenuOpen && pet.QuickMenu is null);
            menu.Dismiss();
        }
        await CheckColdMenuBackdrop(pet, output);
        await CheckMenuPlacement(pet, hwnd, output);

        pet.Settings.Theme = ThemePreference.Light;
        pet.ApplySettings();
        pet.ToggleHidden();
        Native.PostMessage(hwnd, 0x0312, new IntPtr(1), IntPtr.Zero); // Retired WM_HOTKEY route.
        await Task.Delay(100);
        Check("the removed hotkey message leaves a hidden pet hidden", pet.UserHidden);
        pet.HandleTrayMouseUp(System.Windows.Forms.MouseButtons.Right);
        await Task.Delay(240);
        menu = pet.QuickMenu;
        Check("tray right-button route opens light Fluent menu with the pet hidden", menu is { IsVisible: true } && !pet.IsVisible &&
            menu.Resources.MergedDictionaries.Any(d => d.Source?.OriginalString.Contains("Fluent.Light.xaml") == true));
        if (menu is { IsVisible: true })
        {
            SaveOnScreen(menu, Path.Combine(output, "menu-light.png"));
            pet.Engine.Paused = true;
            var restore = FindVisuals<Button>(menu).Single(button => AutomationProperties.GetName(button) == "找回心爱");
            restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check("tray restore button shows the pet and resumes activity", pet.IsVisible && !pet.Engine.Paused);
        }
        pet.RestoreHome();
        if (checkSettings && (File.Exists(Path.Combine(AppContext.BaseDirectory, "Cocoa.Settings.exe")) ||
                              File.Exists(Path.Combine(AppContext.BaseDirectory, "settings", "Cocoa.Settings.exe"))))
        {
            pet.HandleTrayMouseUp(System.Windows.Forms.MouseButtons.Left);
            for (int tries = 0; tries < 32 && pet.SettingsWindowHandle == IntPtr.Zero; tries++)
                await Task.Delay(150);
            var settings = pet.SettingsWindowHandle;
            Check("one tray left-button event opens the bundled settings window", settings != IntPtr.Zero);
            if (settings != IntPtr.Zero) Native.PostMessage(settings, 0x0010, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private static async Task CheckMenuNavigation(PetMenuWindow menu, DesktopArea workArea, string output, string suffix = "")
    {
        var source = new WindowInteropHelper(menu);
        var border = (Border)menu.Content;
        var items = (StackPanel)((ScrollViewer)border.Child).Content;
        var offset = (TranslateTransform)items.RenderTransform;
        int rootMaterial = menu.NativeMaterial;
        bool animationEnabled = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        var trace = new List<object>();
        foreach (var label in new[] { "陪伴模式", "投喂", "从边缘探头" })
        {
            var trigger = FindVisuals<Button>(menu).Single(button => AutomationProperties.GetName(button) == label);
            Native.GetWindowRect(source.Handle, out var root);
            var triggerPoint = trigger.PointToScreen(new Point(0, 0));
            double padding = border.PointToScreen(new Point(0, border.Padding.Top)).Y - border.PointToScreen(new Point(0, 0)).Y;
            trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.GetWindowRect(source.Handle, out var group);
            var open = await SampleTransition(group);
            int height = group.Bottom - group.Top;
            double expected = Math.Clamp(triggerPoint.Y - padding, workArea.Top, workArea.Bottom - height);
            bool anchored = group.Left == root.Left && Math.Abs(group.Top - expected) <= 1;
            Check($"group {label} aligns its back row to the invoking item and stays inside the work area",
                anchored && group.Bottom <= workArea.Bottom && height < root.Bottom - root.Top);
            bool keptMaterial = menu.NativeMaterial == rootMaterial;
            var back = FindVisuals<Button>(menu).Single(button => AutomationProperties.GetName(button) == label);
            if (label == "陪伴模式") SaveOnScreen(menu, Path.Combine(output, $"menu-group{suffix}.png"));
            back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var close = await SampleTransition(root);
            Native.GetWindowRect(source.Handle, out var returned);
            var focused = Keyboard.FocusedElement as DependencyObject;
            Check($"back from {label} restores the root bounds, backdrop and invoking item focus",
                returned.Equals(root) && keptMaterial && menu.NativeMaterial == rootMaterial && menu.IsVisible &&
                focused is not null && AutomationProperties.GetName(focused) == label);
            Check($"group {label} fades and slides within fixed window bounds in both directions",
                open.Stable && close.Stable && open.Complete && close.Complete &&
                open.Animated == animationEnabled && close.Animated == animationEnabled);
            trace.Add(new
            {
                label, root = BoundsOf(root), group = BoundsOf(group), returned = BoundsOf(returned), expectedTop = expected,
                invokingRowTop = triggerPoint.Y, animationEnabled, entering = open, returning = close
            });
        }
        File.WriteAllText(Path.Combine(output, $"menu-transitions{suffix}.json"), JsonSerializer.Serialize(trace, SettingsStore.JsonOptions));

        async Task<MenuTransition> SampleTransition(Native.RECT expected)
        {
            var frames = new List<MenuMotion>();
            bool stable = true;
            for (int index = 0; index < 5; index++)
            {
                Native.GetWindowRect(source.Handle, out var bounds);
                stable &= bounds.Equals(expected);
                frames.Add(new(items.Opacity, offset.X));
                await Task.Delay(index == 3 ? 115 : 22);
            }
            bool animated = frames.Any(frame => frame.Opacity < .99 && Math.Abs(frame.Offset) > .05);
            var last = frames[^1];
            bool complete = last.Opacity == 1 && last.Offset == 0;
            return new(stable, animated, complete, frames);
        }
    }

    private sealed record MenuMotion(double Opacity, double Offset);
    private sealed record MenuTransition(bool Stable, bool Animated, bool Complete, List<MenuMotion> Frames);

    private static IEnumerable<T> FindVisuals<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var item in FindVisuals<T>(child)) yield return item;
        }
    }

    private sealed record MenuBounds(int Left, int Top, int Right, int Bottom);
    private static MenuBounds BoundsOf(Native.RECT rect) => new(rect.Left, rect.Top, rect.Right, rect.Bottom);
    private sealed record MenuPlacementSample(bool FirstShow, MenuBounds Bounds);

    private static async Task CheckMenuPlacement(PetWindow pet, IntPtr petHwnd, string output)
    {
        var trace = new List<object>();
        var oldPosition = pet.Engine.Position;
        var oldTheme = pet.Settings.Theme;
        var oldBackdrop = pet.Settings.Backdrop;
        var area = pet.Engine.Area;

        async Task Verify(string name, Vec anchor, bool tray, Vec? moveTo = null)
        {
            var samples = new List<MenuPlacementSample>();
            IntPtr menuHwnd = IntPtr.Zero;
            bool attached = false;
            void OnSourceCreated(object? sender, EventArgs e)
            {
                if (attached || sender is not PetMenuWindow menu) return;
                attached = true;
                menuHwnd = new WindowInteropHelper(menu).Handle;
                var source = HwndSource.FromHwnd(menuHwnd);
                source.AddHook((IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled) =>
                {
                    if (msg == Native.WindowPositionChanged)
                    {
                        var position = Marshal.PtrToStructure<Native.WindowPosition>(l);
                        bool firstShow = (position.Flags & Native.ShowWindowFlag) != 0;
                        if (firstShow || IsWindowVisible(hwnd))
                            if (Native.GetWindowRect(hwnd, out var bounds))
                                samples.Add(new(firstShow, new(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)));
                    }
                    return IntPtr.Zero;
                });
            }

            EventHandler menuAttached = (sender, _) => ((PetMenuWindow)sender!).SourceInitialized += OnSourceCreated;
            pet.MenuOpening += menuAttached;
            try
            {
                SetCursorPos((int)anchor.X, (int)anchor.Y);
                await Task.Delay(100);
                if (tray)
                {
                    pet.HandleTrayMouseUp(System.Windows.Forms.MouseButtons.Right);
                    if (moveTo is { } elsewhere) SetCursorPos((int)elsewhere.X, (int)elsewhere.Y);
                }
                else if (MoveToPet(anchor, petHwnd))
                {
                    mouse_event(8, 0, 0, 0, UIntPtr.Zero);
                    await Task.Delay(40);
                    mouse_event(16, 0, 0, 0, UIntPtr.Zero);
                }
                await Task.Delay(270);

                MenuBounds? settled = null, expected = null;
                if (menuHwnd != IntPtr.Zero && Native.GetWindowRect(menuHwnd, out var bounds))
                {
                    settled = new(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
                    int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
                    int x = (int)Math.Clamp(anchor.X + width <= area.Right ? anchor.X : anchor.X - width,
                        area.Left, Math.Max(area.Left, area.Right - width));
                    int y = (int)Math.Clamp(anchor.Y + height <= area.Bottom ? anchor.Y : anchor.Y - height,
                        area.Top, Math.Max(area.Top, area.Bottom - height));
                    expected = new(x, y, x + width, y + height);
                }
                bool fixedAtFirstShow = samples.Any(sample => sample.FirstShow) &&
                    samples.All(sample => sample.Bounds == expected);
                Check(name + " opens at its final click-anchored bounds", fixedAtFirstShow && settled == expected);
                trace.Add(new { name, anchorX = anchor.X, anchorY = anchor.Y, expected, settled, samples });
            }
            finally
            {
                pet.MenuOpening -= menuAttached;
                pet.QuickMenu?.Dismiss();
            }
        }

        try
        {
            pet.Settings.Theme = ThemePreference.Dark;
            pet.Settings.Backdrop = BackdropPreference.Blur;
            pet.ApplySettings();
            foreach (bool nearBottom in new[] { false, true })
            {
                pet.Engine.Force(ActionKind.Idle);
                pet.Engine.SetPosition(new Vec(area.Left + area.Width * .46, nearBottom ? area.Bottom - 6 : area.Top + area.Height * .43));
                pet.UpdateVisual();
                await Task.Delay(80);
                var head = FindZone(pet, BodyZone.Head);
                string name = nearBottom ? "bottom pet right-click" : "interior pet right-click";
                if (head is { } point)
                    await Verify(name, new Vec((int)point.X, (int)point.Y), tray: false);
                else
                    Check(name + " has an interactive head", false);
            }
            pet.ToggleHidden();
            var trayPoint = new Vec((int)area.Right - 30, (int)area.Bottom + 10);
            if (trayPoint.Y >= pet.CurrentScreen.Bounds.Bottom)
                trayPoint = trayPoint with { Y = area.Bottom - 8 };
            await Verify("tray right-click near the bottom-right corner", trayPoint, tray: true);
            await Verify("tray right-click with cursor moved before dispatcher runs", trayPoint, tray: true,
                new Vec((int)area.Left + 30, (int)area.Top + 35));
            var edgePoint = new Vec((int)area.Right - 40, (int)area.Bottom - 15);
            SetCursorPos((int)edgePoint.X, (int)edgePoint.Y);
            pet.HandleTrayMouseUp(System.Windows.Forms.MouseButtons.Right);
            await Task.Delay(255);
            if (pet.QuickMenu is { IsVisible: true } edgeMenu)
            {
                await CheckMenuNavigation(edgeMenu, area, output, "-edge");
                edgeMenu.Dismiss();
            }
            else
                Check("tray menu reopens near the screen edge for submenu verification", false);
        }
        finally
        {
            pet.RestoreHome();
            pet.Engine.SetPosition(oldPosition);
            pet.Settings.Theme = oldTheme;
            pet.Settings.Backdrop = oldBackdrop;
            pet.ApplySettings();
            File.WriteAllText(Path.Combine(output, "menu-placement.json"), JsonSerializer.Serialize(trace, SettingsStore.JsonOptions));
        }
    }

    private static Window FixtureWindow(Brush background, bool topmost = false) => new()
    {
        WindowStyle = WindowStyle.None,
        ResizeMode = ResizeMode.NoResize,
        ShowInTaskbar = false,
        ShowActivated = false,
        Topmost = topmost,
        Background = background,
        Width = 120,
        Height = 120
    };

    private static IntPtr PlaceFixture(Window window, int x, int y, int width, int height)
    {
        window.Show();
        var hwnd = new WindowInteropHelper(window).Handle;
        Native.SetWindowPos(hwnd, window.Topmost ? Native.TopmostWindow : IntPtr.Zero,
            x, y, width, height, Native.NoActivate);
        return hwnd;
    }

    private static async Task CheckColdMenuBackdrop(PetWindow pet, string output)
    {
        pet.Settings.Backdrop = BackdropPreference.Blur;
        pet.ApplySettings();
        var area = pet.Engine.Area;
        var fixture = FixtureWindow(Brushes.IndianRed);
        try
        {
            PlaceFixture(fixture, (int)area.Left, (int)area.Top, (int)area.Width, (int)area.Height);
            fixture.Activate();
            int anchorX = (int)(area.Left + area.Width * .43), anchorY = (int)(area.Top + area.Height * .23);
            SetCursorPos(anchorX, anchorY);
            await Task.Delay(240);
            using var warmBacking = CaptureArea(anchorX + 60, anchorY + 60, 1, 1);
            pet.OpenMenu(Native.Cursor);
            await Task.Delay(380);
            if (pet.QuickMenu is not { IsVisible: true } first)
            {
                Check("cold root menu displays the desktop blur", false);
                return;
            }
            using var warm = CaptureOnScreen(first);
            warm.Save(Path.Combine(output, "menu-root-blur-warm.png"));
            first.Dismiss();
            fixture.Background = Brushes.DodgerBlue;
            await Task.Delay(240);
            using var coolBacking = CaptureArea(anchorX + 60, anchorY + 60, 1, 1);
            pet.OpenMenu(Native.Cursor);
            await Task.Delay(380);
            if (pet.QuickMenu is not { IsVisible: true } second)
            {
                Check("cold root menu displays the desktop blur", false);
                return;
            }
            using var cool = CaptureOnScreen(second);
            cool.Save(Path.Combine(output, "menu-root-blur-cool.png"));
            long difference = 0;
            int samples = 0;
            int width = Math.Min(warm.Width, cool.Width), height = Math.Min(warm.Height, cool.Height);
            for (int y = 14; y < height - 14; y += 8)
            for (int x = width * 2 / 3; x < width * 7 / 8; x += 6)
            {
                var a = warm.GetPixel(x, y);
                var b = cool.GetPixel(x, y);
                difference += Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
                samples++;
            }
            double meanDelta = difference / (3.0 * samples);
            var warmPixel = warmBacking.GetPixel(0, 0);
            var coolPixel = coolBacking.GetPixel(0, 0);
            bool fixtureVisible = warmPixel.R > warmPixel.B && coolPixel.B > coolPixel.R;
            File.WriteAllText(Path.Combine(output, "menu-composition.json"),
                JsonSerializer.Serialize(new
                {
                    meanChannelDelta = meanDelta, samples, firstRoot = true,
                    warmBacking = warmPixel.ToArgb(), coolBacking = coolPixel.ToArgb(), fixtureVisible
                }));
            Check("cold root menu displays the desktop blur", fixtureVisible && second.NativeMaterial == 3 && meanDelta >= 8);
            second.Dismiss();
        }
        finally
        {
            pet.QuickMenu?.Dismiss();
            fixture.Close();
        }
    }

    private static bool MoveToPet(Vec point, IntPtr hwnd)
    {
        SetCursorPos((int)point.X, (int)point.Y);
        return TopWindowAt(point) == hwnd;
    }

    private static IntPtr TopWindowAt(Vec point) =>
        GetAncestor(WindowFromPoint(new Native.POINT { X = (int)point.X, Y = (int)point.Y }), 2);

    private static void SaveOnScreen(FrameworkElement element, string file)
    {
        using var bitmap = CaptureOnScreen(element);
        bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static System.Drawing.Bitmap CaptureOnScreen(FrameworkElement element)
    {
        var origin = element.PointToScreen(new Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(element);
        int width = (int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY);
        return CaptureArea((int)origin.X, (int)origin.Y, width, height);
    }

    private static System.Drawing.Bitmap CaptureArea(int left, int top, int width, int height)
    {
        var bitmap = new System.Drawing.Bitmap(width, height);
        using var destination = System.Drawing.Graphics.FromImage(bitmap);
        using var screen = System.Drawing.Graphics.FromHwnd(IntPtr.Zero);
        var targetDc = destination.GetHdc();
        var screenDc = screen.GetHdc();
        try
        {
            const uint copyLayeredWindows = 0x40CC0020; // SRCCOPY | CAPTUREBLT
            if (!BitBlt(targetDc, 0, 0, width, height, screenDc, left, top, copyLayeredWindows))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            screen.ReleaseHdc(screenDc);
            destination.ReleaseHdc(targetDc);
        }
        return bitmap;
    }

    private static Vec LocalToScreen(PetWindow pet,Point point)
    {
        var p=pet.View.PointToScreen(point); return new Vec(p.X,p.Y);
    }
    private static Vec? FindZone(PetWindow pet,BodyZone zone)
    {
        Point preferred = zone switch
        {
            BodyZone.Head => new Point(240, 130),
            BodyZone.Waist => new Point(204, 231),
            BodyZone.Feet => new Point(240, 288),
            _ => new Point(240, 211)
        };
        Vec? best = null;
        double closest = double.MaxValue;
        for (int y = 85; y < 310; y += 3)
        for (int x = 120; x < 360; x += 3)
        {
            var candidate = new Point(x, y);
            double distance = (candidate - preferred).LengthSquared;
            if (distance >= closest) continue;
            var point = LocalToScreen(pet, candidate);
            if (pet.HitAt(point) != zone || pet.HitAt(point + new Vec(2, 0)) != zone ||
                pet.HitAt(point - new Vec(2, 0)) != zone || pet.HitAt(point + new Vec(0, 2)) != zone ||
                pet.HitAt(point - new Vec(0, 2)) != zone) continue;
            closest = distance;
            best = point;
        }
        return best;
    }
    private static void Check(string name,bool pass) => Results.Add(new{name,pass});
    private static void SaveWindow(PetWindow pet,string file) => SaveVisual(pet.View,480,330,file);
    internal static void SaveVisual(Visual visual,int width,int height,string file,double dpi=96)
    {
        var target=new RenderTargetBitmap(width,height,dpi,dpi,PixelFormats.Pbgra32); target.Render(visual);
        var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(target));
        using var stream=File.Create(file); encoder.Save(stream);
    }
}
