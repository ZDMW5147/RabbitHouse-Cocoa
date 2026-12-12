using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Cocoa.Core;
using Forms = System.Windows.Forms;

namespace Cocoa.Desktop;

public sealed class PetWindow : Window
{
    public const string WindowTitle = "Rabbit House · 心爱桌宠";
    public PetEngine Engine { get; }
    public PetView View { get; } = new() { Width = PetView.CanvasWidth, Height = PetView.CanvasHeight };
    public SpriteCatalog Catalog { get; private set; }
    public SettingsStore Store { get; }
    public PetSettings Settings => Engine.Settings;
    public Forms.Screen CurrentScreen { get; private set; }
    public bool UserHidden { get; private set; }
    public bool FullscreenHidden { get; private set; }
    public bool MenuOpen => QuickMenu is { IsVisible: true };
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly Viewbox _box;
    private Forms.NotifyIcon? _tray;
    internal PetMenuWindow? QuickMenu { get; private set; }
    internal event EventHandler? MenuOpening;
    private Process? _settingsProcess;
    internal LadderWindow? Ladder { get; private set; }
    private ControlServer? _control;
    internal SpriteWardrobe Wardrobe { get; }
    private IntPtr _handle;
    private double _lastTime, _lastEnvironment, _lastSave;
    private Vec _lastCursor, _downCursor, _heldCursor, _dragOffset, _dockHoverAt;
    private bool _pointerDown, _dragging, _touchStarted;
    private bool _computerMouseThrough;
    private EdgeSide? _dragEdge;
    private BodyZone _downZone;
    private double _pressAt, _windowX, _windowY, _lastDragRaise;
    private double _dockHoverSince = -1;
    private bool _dockHoverGreeted;
    private double _pixelScale = 1;
    private int _lastX = int.MinValue, _lastY, _lastW, _lastH;
    private bool _closing;
    private bool _systemDark = IsSystemDark();
    private string _lastFrameId="",_lastBubble="";
    private bool _lastShowBubble,_lastPause,_lastDark,_lastDebug,_lastTrip;
    private double _lastDizzyPhase, _lastDizzyOpacity;
    private Rect _lastClip=Rect.Empty;
    public event System.Action? Updated;

    internal PetWindow(PetSettings settings, SettingsStore store, SpriteCatalog catalog, SpriteWardrobe wardrobe)
    {
        Title = Program.IsTesting ? $"{WindowTitle}（测试 {Environment.ProcessId}）" : WindowTitle;
        Store = store;
        Catalog = catalog;
        Wardrobe = wardrobe;
        CurrentScreen = Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == settings.MonitorDevice)
            ?? Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
        Engine = new PetEngine(settings, Native.WorkArea(CurrentScreen));
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
        Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false;
        Topmost = settings.Topmost; Width = PetView.CanvasWidth * settings.Scale; Height = PetView.CanvasHeight * settings.Scale;
        _box = new Viewbox { Child = View, Stretch = Stretch.Fill }; Content = _box;
        SourceInitialized += OnSourceInitialized;
        PreviewMouseLeftButtonDown += OnMouseDown;
        PreviewMouseLeftButtonUp += OnMouseUp;
        PreviewMouseMove += OnMouseMove;
        PreviewMouseRightButtonUp += (_, e) => { OpenMenu(Native.Cursor); e.Handled = true; };
        LostMouseCapture += (_, _) =>
        {
            if (_pointerDown && !Native.PrimaryButtonDown) FinishPointer(_heldCursor);
        };
        Closed += (_, _) => Cleanup();
        _timer.Interval = TimeSpan.FromMilliseconds(33);
        _timer.Tick += (_, _) => Tick();
        View.Frame = Catalog.Get(ActionKind.Idle, 0);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _handle = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(_handle); source.AddHook(WndProc);
        long style = Native.GetWindowLongPtr(_handle, Native.GwlExStyle).ToInt64();
        Native.SetWindowLongPtr(_handle, Native.GwlExStyle, new IntPtr(style | Native.WsExToolWindow | Native.WsExNoActivate));
        _lastCursor = Native.Cursor; _lastTime = _watch.Elapsed.TotalSeconds;
        _control = new ControlServer(this);
        CreateTray(); ApplySettings(); UpdateVisual(); _timer.Start();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplayChanged;
    }

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message == 0x21) { handled = true; return new IntPtr(3); } // MA_NOACTIVATE
        if (message == 0x84 && !_pointerDown && !MenuOpen)
        {
            var cursor = Native.Cursor;
            handled = true;
            return new IntPtr(HitAt(cursor) == BodyZone.None ? -1 : 1);
        }
        if (message == Native.WmAppRestore) { RestoreHome(); handled = true; }
        if (message == Native.WmAppSettings){OpenSettings();handled=true;}
        if (message == 0x02E0) Dispatcher.BeginInvoke(new System.Action(ApplySettings)); // WM_DPICHANGED
        if (message is 0x001A or 0x031A) _systemDark = IsSystemDark(); // WM_SETTINGCHANGE / WM_THEMECHANGED
        return IntPtr.Zero;
    }

    private void Tick()
    {
        if (_closing) return;
        double now = _watch.Elapsed.TotalSeconds, dt = Math.Clamp(now - _lastTime, 0, .25); _lastTime = now;
        var cursor = Native.Cursor;
        if (now - _lastEnvironment > .75)
        {
            _lastEnvironment = now;
            if (Settings.Theme == ThemePreference.System) _systemDark = IsSystemDark();
            bool fullscreen = Settings.HideOnFullscreen && Native.IsFullscreen(CurrentScreen, _handle);
            if (fullscreen != FullscreenHidden) { FullscreenHidden = fullscreen; UpdateVisibility(); }
            if (!Forms.Screen.AllScreens.Any(s => s.DeviceName == CurrentScreen.DeviceName)) SelectScreen(Forms.Screen.PrimaryScreen!);
        }
        if (!UserHidden && !FullscreenHidden && !MenuOpen)
        {
            if (_pointerDown)
            {
                // A no-activate layered window can miss mouse-up when an animation
                // moves the sprite out from under the held button.
                if (!Native.PrimaryButtonDown)
                {
                    FinishPointer(_heldCursor);
                    if (Engine.IsFallingFromDrag) dt = 0;
                }
                else
                {
                    if (cursor != _heldCursor) MoveHeldPointer(cursor);
                    if (!_dragging && !_touchStarted && !Engine.IsDocked && now - _pressAt > .25) StartTouch();
                }
            }
            double speed = dt > .001 ? cursor.Distance(_lastCursor) / dt : 0;
            Engine.Tick(dt, new WorldSnapshot(cursor, speed, Native.IdleSeconds, DateTime.Now.Hour,
                DpiScale: DpiScale, PointerHeld: _pointerDown));
            if (!_pointerDown && Engine.Action == ActionKind.EdgePeek && HitAt(cursor) != BodyZone.None &&
                Engine.ActionTime > 2 && speed > 25)
                Engine.DiscoverPeek();
            UpdateDockHover(cursor, now);
        }
        _lastCursor = cursor;
        UpdateVisual();
        UpdateTickInterval();
        if (now - _lastSave > 40 && !_dragging && !Engine.IsAtEdge) { SaveSettings(); _lastSave = now; }
        Updated?.Invoke();
    }

    private void UpdateTickInterval()
    {
        int milliseconds = UserHidden || FullscreenHidden || Engine.Action == ActionKind.Sleep || Engine.Paused
            ? 120 : Engine.IsFallingFromDrag && !MenuOpen ? 8 : 33;
        var interval = TimeSpan.FromMilliseconds(milliseconds);
        if (_timer.Interval != interval) _timer.Interval = interval;
    }

    private void UpdateDockHover(Vec cursor, double now)
    {
        if (!Engine.IsDocked)
        {
            _dockHoverSince = -1;
            _dockHoverGreeted = false;
            return;
        }
        if (HitAt(cursor) == BodyZone.None)
        {
            _dockHoverSince = -1;
            if (Engine.Action != ActionKind.DockWave && cursor != _dockHoverAt)
                _dockHoverGreeted = false;
            return;
        }
        if (Engine.Paused || _pointerDown || _dockHoverGreeted || Engine.Action == ActionKind.DockWave) return;
        if (_dockHoverSince < 0) _dockHoverSince = now;
        if (now - _dockHoverSince < .34) return;
        _dockHoverGreeted = true;
        _dockHoverAt = cursor;
        Engine.GreetFromDock();
    }

    public void UpdateVisual()
    {
        var gazeDelta=Engine.Cursor-new Vec(Engine.Position.X,Engine.Position.Y-Engine.CharacterHeight*.75);
        int gaze=0;
        if(gazeDelta.Distance(new Vec(0,0))<Engine.CharacterHeight*3)
            gaze=Math.Abs(gazeDelta.X)>Engine.CharacterHeight*.25?Math.Sign(gazeDelta.X):gazeDelta.Y<-70?-2:gazeDelta.Y>80?2:0;
        View.Frame = Catalog.Get(Engine.AnimationAction, Engine.AnimationTime, Engine.Facing, Engine.ReactionVariant,
            Engine.TouchAge, Engine.PeekSide, Engine.IsFallen, gaze, Engine.IsDocked, Engine.IsDizzy,
            playbackCycles: Engine.IsClimbing ? Engine.ClimbCycle : null);
        View.ShowBubble = Settings.Bubbles && Engine.Time < Engine.BubbleUntil && !Engine.IsAtEdge;
        View.Bubble = Engine.Bubble; View.PauseBadge = Engine.Paused;
        View.TripEnabled = Engine.CanTrip;
        View.DizzyOpacity = Math.Min(1, Engine.DizzyRemaining / .5);
        View.DizzyPhase = Engine.IsDizzy ? Engine.Time * 6.5 : 0;
        double? magicCircleAngle = Settings.OutfitId == "magic-academy" && Engine.Action == ActionKind.UseComputer
            ? PetView.MagicCircleRotation(Engine.ActionTime)
            : null;
        bool magicCircleChanged = View.MagicCircleAngle != magicCircleAngle;
        View.MagicCircleAngle = magicCircleAngle;
        View.DarkTheme = Settings.Theme == ThemePreference.Dark || Settings.Theme == ThemePreference.System && _systemDark;
        QuickMenu?.ApplyAppearance(Settings.Backdrop, View.DarkTheme);
        _pixelScale = Math.Min(Settings.Scale * DpiScale,Math.Max(.4,(Engine.Area.Height-24)/232));
        Engine.CharacterHeight = 220 * _pixelScale;
        double x = Engine.Position.X, y = Engine.Position.Y;
        double anchorX = 240, anchorY = 306;
        var area = Engine.Area;
        double inset = Math.Min(100 * _pixelScale, area.Width / 2);
        if (Engine.IsDocked && View.Frame.DockGrip is { } grip)
        {
            var frameRect = View.FrameRect;
            anchorX = frameRect.X + grip.X * frameRect.Width / View.Frame.PixelWidth;
            anchorY = frameRect.Y + grip.Y * frameRect.Height / View.Frame.PixelHeight;
            if (Engine.PeekSide == EdgeSide.Bottom)
            {
                x = Math.Clamp(x, area.Left + inset, area.Right - inset) + Engine.CharacterHeight * .17;
                y = area.Bottom;
                if (Engine.Action == ActionKind.DockWave)
                {
                    double raised = Math.Clamp(Math.Min(Engine.ActionTime / .17, (Engine.Duration - Engine.ActionTime) / .19), 0, 1);
                    y += (1 - raised * raised * (3 - 2 * raised)) * Engine.CharacterHeight * .14;
                }
            }
            else
            {
                x = Engine.PeekSide == EdgeSide.Left ? area.Left : area.Right;
                anchorY = 306;
            }
        }
        else if (Engine.IsAtEdge)
        {
            double edgeX, edgeY;
            if (Engine.PeekSide == EdgeSide.Bottom)
            {
                edgeX = Math.Clamp(x, area.Left + inset, area.Right - inset);
                edgeY = area.Bottom + (1 - Engine.Reveal) * Engine.CharacterHeight;
            }
            else
            {
                double extra=Math.Clamp((Engine.Reveal-.75)/.25,0,1);extra=extra*extra*(3-2*extra);
                double edgeOffset=((Engine.Reveal-.6)*.6+extra*.16)*Engine.CharacterHeight;
                edgeX = Engine.PeekSide == EdgeSide.Left ? area.Left+edgeOffset : area.Right-edgeOffset;
                double peekTop = area.Top + Math.Min(Engine.CharacterHeight, area.Height * .8);
                edgeY = Math.Clamp(y, peekTop, area.Bottom - 6);
            }
            x += (edgeX - x) * Engine.EdgeEntryBlend;
            y += (edgeY - y) * Engine.EdgeEntryBlend;
        }
        _windowX = x - anchorX * _pixelScale; _windowY = y - anchorY * _pixelScale;
        int px = (int)Math.Round(_windowX), py = (int)Math.Round(_windowY);
        int pw = (int)Math.Round(PetView.CanvasWidth * _pixelScale), ph = (int)Math.Round(PetView.CanvasHeight * _pixelScale);
        if (_handle != IntPtr.Zero && (_lastX != px || _lastY != py || _lastW != pw || _lastH != ph))
        {
            Native.SetWindowPos(_handle, _dragging ? Native.TopmostWindow : IntPtr.Zero, px, py, pw, ph,
                Native.NoActivate | (_dragging ? 0u : Native.NoZOrder));
            _lastX = px; _lastY = py; _lastW = pw; _lastH = ph;
        }
        if (_dragging && _watch.Elapsed.TotalSeconds - _lastDragRaise >= .12) RaiseHeldPet();
        if (_handle != IntPtr.Zero && Engine.IsClimbing && IsVisible && !UserHidden && !FullscreenHidden)
        {
            Ladder ??= new LadderWindow();
            Ladder.Place(_handle, Engine, _pixelScale, Settings.Topmost);
        }
        else if (Ladder is { IsVisible: true }) Ladder.Hide();
        // Clip to selected monitor/work area even when another monitor adjoins it.
        var clip = Engine.IsAtEdge || Engine.IsClimbing ? area : Native.Bounds(CurrentScreen);
        double left = Math.Clamp((clip.Left - _windowX) / _pixelScale, 0, PetView.CanvasWidth);
        double top = Math.Clamp((clip.Top - _windowY) / _pixelScale, 0, PetView.CanvasHeight);
        double right = Math.Clamp((clip.Right - _windowX) / _pixelScale, left, PetView.CanvasWidth);
        double bottom = Math.Clamp((clip.Bottom - _windowY) / _pixelScale, top, PetView.CanvasHeight);
        var clipRect=new Rect(left, top, right-left, bottom-top);
        bool clipChanged=_lastClip!=clipRect;
        if(clipChanged){View.Clip=new RectangleGeometry(clipRect);_lastClip=clipRect;}
        UpdateComputerHitTesting();
        if(clipChanged || magicCircleChanged || _lastFrameId!=View.Frame.Id || _lastShowBubble!=View.ShowBubble || _lastBubble!=View.Bubble ||
            _lastPause!=View.PauseBadge || _lastDark!=View.DarkTheme || _lastDebug!=View.DebugZones || _lastTrip!=View.TripEnabled ||
            _lastDizzyPhase != View.DizzyPhase || _lastDizzyOpacity != View.DizzyOpacity)
        {
            View.InvalidateVisual();_lastFrameId=View.Frame.Id;_lastShowBubble=View.ShowBubble;_lastBubble=View.Bubble;
            _lastPause=View.PauseBadge;_lastDark=View.DarkTheme;_lastDebug=View.DebugZones;
            _lastTrip=View.TripEnabled;
            _lastDizzyPhase = View.DizzyPhase; _lastDizzyOpacity = View.DizzyOpacity;
        }
    }

    private void UpdateComputerHitTesting()
    {
        if (_handle == IntPtr.Zero || (!_computerMouseThrough && Engine.Action != ActionKind.UseComputer)) return;
        bool passThrough = Engine.Action == ActionKind.UseComputer && !_pointerDown && HitAt(Native.Cursor) == BodyZone.None;
        if (passThrough == _computerMouseThrough) return;
        long style = Native.GetWindowLongPtr(_handle, Native.GwlExStyle).ToInt64();
        long next = passThrough ? style | Native.WsExTransparent : style & ~Native.WsExTransparent;
        Native.SetWindowLongPtr(_handle, Native.GwlExStyle, new IntPtr(next));
        _computerMouseThrough = passThrough;
    }

    public BodyZone HitAt(Vec screenPoint)
    {
        if (_pixelScale <= 0) return BodyZone.None;
        var point = new Point((screenPoint.X - _windowX) / _pixelScale, (screenPoint.Y - _windowY) / _pixelScale);
        if (View.Clip != null && !View.Clip.FillContains(point)) return BodyZone.None;
        return View.HitZone(point);
    }
    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        var cursor = Native.Cursor;
        if (_pointerDown) FinishPointer(_heldCursor);
        _downZone = HitAt(cursor);
        if (_downZone == BodyZone.None || Engine.Paused) return;
        _pointerDown = true; _dragging = false; _touchStarted = false;
        _dockHoverSince = -1;
        _heldCursor = _downCursor = cursor; _pressAt = _watch.Elapsed.TotalSeconds;
        var displayedPosition = new Vec(_windowX + 240 * _pixelScale, _windowY + 306 * _pixelScale);
        _dragOffset = displayedPosition - cursor;
        CaptureMouse(); e.Handled = true;
        if (!Engine.IsDocked && _downZone is BodyZone.Feet or BodyZone.Waist) StartTouch();
    }
    private void StartTouch()
    {
        if (_touchStarted || _dragging) return;
        _touchStarted = true;
        Engine.BeginTouch(_downZone);
    }
    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_pointerDown) return;
        var cursor = Native.Cursor;
        if (e.LeftButton == MouseButtonState.Released) FinishPointer(_heldCursor);
        else MoveHeldPointer(cursor);
    }

    private void MoveHeldPointer(Vec cursor)
    {
        _heldCursor = cursor;
        var distance = cursor.Distance(_downCursor);
        bool grabBody = (_downZone == BodyZone.Body || Engine.IsDocked) && distance > 7 * _pixelScale;
        bool pullOutside = distance > 40 * _pixelScale && HitAt(cursor) == BodyZone.None;
        if (!_dragging && (grabBody || pullOutside))
        {
            _dragging = true;
            Engine.BeginDrag(cursor);
            Topmost = true;
            RaiseHeldPet();
        }
        if (_dragging) UpdateDrag(cursor);
    }

    private void RaiseHeldPet()
    {
        _lastDragRaise = _watch.Elapsed.TotalSeconds;
        if (_handle != IntPtr.Zero)
            Native.SetWindowPos(_handle, Native.TopmostWindow, 0, 0, 0, 0,
                Native.NoActivate | Native.NoMove | Native.NoSize);
    }

    private void UpdateDrag(Vec cursor, bool dropping = false)
    {
        var screen = Forms.Screen.FromPoint(new System.Drawing.Point((int)cursor.X, (int)cursor.Y));
        if (screen.DeviceName != CurrentScreen.DeviceName)
        {
            CurrentScreen = screen;
            Engine.SetArea(Native.WorkArea(screen));
            Settings.MonitorDevice = screen.DeviceName;
            _dragEdge = null;
        }

        var area = Engine.Area;
        double threshold = 24 * DpiScale;
        var position = cursor + _dragOffset;
        // Hysteresis steadies the preview. A real drop has to qualify on its
        // own, with both the pointer and the unsnapped sprite near that edge.
        var edge = Settings.EdgePeeking ? area.FindDockEdge(cursor, threshold, dropping ? null : _dragEdge) : null;
        double spriteReach = threshold + Engine.CharacterHeight * .24;
        _dragEdge = edge is { } side && area.DistanceToEdge(position, side) <= spriteReach ? side : null;
        double edgeInset = Math.Min(Engine.CharacterHeight * .25, area.Width / 2);
        position = _dragEdge switch
        {
            EdgeSide.Left => new Vec(area.Left + edgeInset, position.Y),
            EdgeSide.Right => new Vec(area.Right - edgeInset, position.Y),
            EdgeSide.Bottom => new Vec(position.X, area.Bottom - 6),
            _ => position
        };
        Engine.DragTo(position);
        UpdateVisual();
    }
    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pointerDown) return;
        FinishPointer(Native.Cursor);
        e.Handled = true;
    }

    private void FinishPointer(Vec cursor)
    {
        if (!_dragging && !_touchStarted) StartTouch();
        if (_dragging) UpdateDrag(cursor, dropping: true);
        ReleasePointer(dropped: true);
    }
    public void ReleasePointer(bool dropped = false)
    {
        if (!_pointerDown) return;
        _pointerDown = false;
        if (_dragging)
        {
            Engine.EndDrag(dropped ? _dragEdge : null);
            if (Engine.IsFallingFromDrag)
            {
                _lastTime = _watch.Elapsed.TotalSeconds;
                UpdateTickInterval();
            }
            _dockHoverGreeted = Engine.IsDocked;
            _dockHoverSince = -1;
            _dockHoverAt = Native.Cursor;
        }
        else Engine.EndTouch();
        _dragEdge = null;
        _dragging = false; _touchStarted = false;
        Topmost = Settings.Topmost;
        if (IsMouseCaptured) ReleaseMouseCapture();
        UpdateVisual();
    }

    public void ApplySettings()
    {
        Settings.Validate(); Topmost = _dragging || Settings.Topmost;
        if (Settings.Theme == ThemePreference.System) _systemDark = IsSystemDark();
        if(!Settings.ChaseCursor && Engine.Action==ActionKind.Seek)Engine.Force(ActionKind.Idle);
        if (!Settings.Tickling && Engine.Action is ActionKind.Tickle or ActionKind.TickleRecover or ActionKind.GuardWaist or ActionKind.TickleFlee)
        {
            Engine.EndTouch();
            Engine.Force(ActionKind.Idle);
        }
        if (!Settings.EdgePeeking && Engine.IsDocked) Engine.Home();
        Width = PetView.CanvasWidth * Settings.Scale; Height = PetView.CanvasHeight * Settings.Scale;
        Engine.CharacterHeight = 220 * Settings.Scale * DpiScale;
        if (!Engine.IsAtEdge && !Engine.IsClimbing && Engine.Action != ActionKind.Dragged) Engine.SetPosition(Engine.Position);
        try { if (!Program.IsTesting) StartupRegistration.Apply(Settings.StartWithWindows); }
        catch (Exception ex) { Program.Log("开机启动设置失败：" + ex.Message); Settings.StartWithWindows = false; }
        SaveSettings(); UpdateVisual();
    }
    internal string? ChangeOutfit(string id, SpriteCatalog? next)
    {
        if (id == Settings.OutfitId) return null;
        if (_closing) return "心爱正在退出。";
        if (next is null) return "这套服装的资源不完整，仍使用当前服装。";

        string previous = Settings.OutfitId;
        Settings.OutfitId = id;
        if (!SaveSettings())
        {
            Settings.OutfitId = previous;
            return Store.LastWarning ?? "服装选择未能保存，请重试。";
        }

        Catalog = next;
        _lastFrameId = "";
        UpdateVisual();
        return null;
    }

    public bool SaveSettings()
    {
        Settings.MonitorDevice = CurrentScreen.DeviceName;
        if (Settings.RememberPosition && !Engine.IsAtEdge && !Engine.IsClimbing && Engine.Action != ActionKind.Dragged)
        { Settings.X = Engine.Position.X; Settings.Y = Engine.Position.Y; }
        if (!Settings.RememberPosition) { Settings.X = null; Settings.Y = null; }
        return Store.Save(Settings);
    }
    public void SelectScreen(Forms.Screen screen)
    { ReleasePointer(); CurrentScreen = screen; Engine.SetArea(Native.WorkArea(screen), true); Settings.MonitorDevice = screen.DeviceName; ApplySettings(); }
    private void DisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(new System.Action(() =>
    {
        var screen = Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == CurrentScreen.DeviceName) ?? Forms.Screen.PrimaryScreen!;
        SelectScreen(screen);
    }));
    public void RestoreHome()
    { UserHidden = false; Engine.Paused = false; Engine.Home(); UpdateVisibility(); UpdateVisual(); }
    public void ToggleHidden() { ReleasePointer(); UserHidden = !UserHidden; UpdateVisibility(); }
    private void UpdateVisibility()
    {
        if (UserHidden || FullscreenHidden)
        {
            ReleasePointer();
            Ladder?.Hide();
            Hide();
        }
        else if (!IsVisible) Show();
    }
    private double DpiScale => _handle == IntPtr.Zero ? 1 : Math.Max(96, Native.GetDpiForWindow(_handle)) / 96.0;
    public void TogglePause() { ReleasePointer(); Engine.Paused = !Engine.Paused; }
    public void OpenSettings()
    {
        QuickMenu?.Dismiss();
        if (_settingsProcess is { HasExited: false })
        {
            var hwnd = SettingsWindowHandle;
            if (hwnd != IntPtr.Zero)
            {
                Native.ShowWindow(hwnd, 9);
                Native.SetForegroundWindow(hwnd);
            }
            return;
        }
        string? executable = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir=dir.Parent)
        {
            var published=Path.Combine(dir.FullName,"Cocoa.Settings.exe");
            var legacy=Path.Combine(dir.FullName,"settings","Cocoa.Settings.exe");
            var development=Path.Combine(dir.FullName,"src","Cocoa.Settings","bin","Debug","net10.0-windows","win-x64","Cocoa.Settings.exe");
            executable = new[] { published, legacy, development }.FirstOrDefault(File.Exists);
            if (executable != null) break;
        }
        if(executable==null){MessageBox.Show("设置程序未找到，请完整解压程序文件夹。","Rabbit House");return;}
        var start=new ProcessStartInfo(executable){UseShellExecute=false};
        start.ArgumentList.Add("--pipe"); start.ArgumentList.Add(_control!.PipeName);
        _settingsProcess=Process.Start(start);
    }
    internal IntPtr SettingsWindowHandle
    {
        get
        {
            if (_settingsProcess is not { HasExited: false } process) return IntPtr.Zero;
            process.Refresh();
            return process.MainWindowHandle;
        }
    }
    private static bool IsSystemDark()
    { try { return (int?)Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1)==0; } catch { return false; } }
    internal void OpenMenu(Vec anchor)
    {
        if (_closing || MenuOpen) return;
        ReleasePointer();
        UpdateVisual();
        var modes = new[]
        {
            (BehaviorMode.Quiet, "安静陪伴"), (BehaviorMode.Playful, "主动互动"), (BehaviorMode.Autonomous, "自主决策")
        }.Select(pair => new MenuEntry(pair.Item2, Settings.Mode == pair.Item1 ? "\uE73E" : "",
            () => { Settings.Mode = pair.Item1; ApplySettings(); })).ToArray();
        var edges = new[] { (EdgeSide.Left, "左侧", "\uE90C"), (EdgeSide.Right, "右侧", "\uE90D"), (EdgeSide.Bottom, "下方", "\uE90E") }
            .Select(pair => new MenuEntry(pair.Item2, pair.Item3, () => Engine.BeginPeek(pair.Item1))).ToArray();
        var menu = new PetMenuWindow(
        [
            new("设置与动作预览…", "\uE713", OpenSettings),
            null,
            new("陪伴模式", "\uE8D4", Children: modes),
            new("投喂", "\uEC32", Children:
            [
                new("送一杯咖啡", "\uEC32", () => Engine.Feed(true)),
                new("送一块面包", "\uE735", () => Engine.Feed(false))
            ]),
            new("从边缘探头", "\uE90C", Children: edges),
            new(Settings.Bubbles ? "关闭对话气泡" : "开启对话气泡", "\uE90A",
                () => { Settings.Bubbles = !Settings.Bubbles; ApplySettings(); }),
            null,
            new(Engine.Paused ? "继续活动" : "暂停活动", Engine.Paused ? "\uE768" : "\uE769", TogglePause),
            new("找回心爱", "\uE80F", RestoreHome),
            new(UserHidden ? "显示心爱" : "隐藏心爱", "\uE890", ToggleHidden),
            new("退出", "\uE711", Close)
        ], Settings.Backdrop, View.DarkTheme);
        menu.Closed += (_, _) => QuickMenu = null;
        QuickMenu = menu;
        MenuOpening?.Invoke(menu, EventArgs.Empty);
        menu.ShowAt(anchor);
    }
    private void CreateTray()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "assets", "cocoa.ico");
        _tray = new Forms.NotifyIcon { Text = Title, Icon = new System.Drawing.Icon(iconPath), Visible = true };
        _tray.MouseUp += (_, e) => HandleTrayMouseUp(e.Button);
    }
    internal void HandleTrayMouseUp(Forms.MouseButtons button)
    {
        if (button == Forms.MouseButtons.Left) Dispatcher.BeginInvoke(new System.Action(OpenSettings));
        if (button == Forms.MouseButtons.Right)
        {
            var anchor = Native.Cursor;
            Dispatcher.BeginInvoke(new System.Action(() => OpenMenu(anchor)));
        }
    }
    private void Cleanup()
    {
        _closing = true; _timer.Stop(); SaveSettings();
        Ladder?.Close();
        QuickMenu?.Dismiss();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        _tray?.Dispose(); _control?.Dispose();
        if(_settingsProcess is {HasExited:false})_settingsProcess.CloseMainWindow();
        Application.Current.Shutdown();
    }
}
