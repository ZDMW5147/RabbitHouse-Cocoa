using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using Cocoa.Core;
using Forms = System.Windows.Forms;

namespace Cocoa.Desktop;

internal sealed record MenuEntry(string Label, string Glyph = "", Action? Command = null, MenuEntry[]? Children = null);

internal sealed class PetMenuWindow : Window
{
    private const int ImmersiveDarkMode = 20, CornerPreference = 33, SystemBackdropType = 38;
    internal const string WindowTitle = "心爱快捷菜单";
    private const double MenuWidth = 242, ContentWidth = 215;
    private static readonly Duration TransitionDuration = new(TimeSpan.FromMilliseconds(150));
    private static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private readonly MenuEntry?[] _entries;
    private readonly StackPanel _items = new();
    private readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Focusable = false
    };
    private readonly TranslateTransform _pageOffset = new();
    private readonly Border _surface = new() { Padding = new Thickness(4), CornerRadius = new CornerRadius(12) };
    private readonly SolidColorBrush _ink = new(), _secondary = new(), _line = new();
    private BackdropPreference _preset;
    private bool _dark, _closing;
    private Vec _anchor;
    private Point _groupTop;
    private MenuEntry? _activeGroup;
    private double _rootScrollOffset;
    private DesktopArea _workArea;
    private IntPtr _handle;

    internal int NativeMaterial { get; private set; }
    internal byte SurfaceAlpha => ((SolidColorBrush)_surface.Background).Color.A;

    public PetMenuWindow(MenuEntry?[] entries, BackdropPreference preset, bool dark)
    {
        _entries = entries;
        Title = WindowTitle;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        Topmost = true;
        Width = MenuWidth;
        FontSize = 13;
        FontFamily = new FontFamily("Segoe UI");
        Content = _surface;
        _surface.Child = _scroll;
        _scroll.Content = _items;
        _items.RenderTransform = _pageOffset;
        KeyboardNavigation.SetTabNavigation(_items, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(_items, KeyboardNavigationMode.Cycle);
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            GlassFrameThickness = WindowChrome.GlassFrameCompleteThickness,
            ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });
        WindowChrome.SetIsHitTestVisibleInChrome(_surface, true);
        ApplyAppearance(preset, dark);
        ShowRoot();

        Activated += (_, _) => CaptureOutsideClicks();
        ContentRendered += (_, _) => RefreshVisibleMaterial();
        Deactivated += (_, _) => Dismiss();
        Mouse.AddPreviewMouseDownOutsideCapturedElementHandler(this, (_, _) => Dismiss());
        AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler((_, _) =>
            Dispatcher.BeginInvoke(CaptureOutsideClicks, DispatcherPriority.Input)), true);
        PreviewKeyDown += OnMenuKey;
        Closed += (_, _) =>
        {
            _closing = true;
            if (IsMouseCaptureWithin) Mouse.Capture(null);
        };
    }

    public void ShowAt(Vec position)
    {
        _anchor = position;
        _workArea = Native.WorkArea(Forms.Screen.FromPoint(new System.Drawing.Point((int)position.X, (int)position.Y)));
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).EnsureHandle());
        _handle = source.Handle;
        var style = Native.GetWindowLongPtr(_handle, Native.GwlExStyle).ToInt64();
        Native.SetWindowLongPtr(_handle, Native.GwlExStyle, new IntPtr(style | Native.WsExToolWindow));
        // A small hidden window at the center gets the anchor monitor's DPI,
        // even when the click is next to an adjoining monitor.
        Native.SetWindowPos(_handle, IntPtr.Zero,
            (int)(_workArea.Left + _workArea.Width / 2), (int)(_workArea.Top + _workArea.Height / 2), 1, 1,
            Native.NoZOrder | Native.NoActivate);
        source.AddHook(PlaceOnFirstShow);
        ResizeToContent();
        Show();
        if (_closing) return;
        source.RemoveHook(PlaceOnFirstShow);
        PlayTransition(0);
        Activate();
        CaptureOutsideClicks();
        // The first chrome/layout pass can replace the glass settings that were
        // applied to the hidden HWND. Apply them again to the presented menu.
        Dispatcher.BeginInvoke(RefreshVisibleMaterial, DispatcherPriority.Loaded);
    }

    private IntPtr PlaceOnFirstShow(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != Native.WindowPositionChanging) return IntPtr.Zero;
        var position = Marshal.PtrToStructure<Native.WindowPosition>(lParam);
        if ((position.Flags & Native.ShowWindowFlag) == 0) return IntPtr.Zero;
        // WPF can supply its startup position again when showing a hidden HWND.
        // Clamp the very same operation that sets WS_VISIBLE.
        int width = position.Width, height = position.Height;
        if ((position.Flags & Native.NoSize) != 0)
        {
            if (!Native.GetWindowRect(hwnd, out var rect)) return IntPtr.Zero;
            width = rect.Right - rect.Left;
            height = rect.Bottom - rect.Top;
        }
        (position.X, position.Y) = MenuPosition(width, height);
        position.Flags &= ~Native.NoMove;
        Marshal.StructureToPtr(position, lParam, false);
        return IntPtr.Zero;
    }

    private void RefreshVisibleMaterial()
    {
        if (!_closing && IsVisible) ApplyMaterial();
    }

    public void ApplyAppearance(BackdropPreference preset, bool dark)
    {
        if (Resources.MergedDictionaries.Count > 0 && _dark == dark && _preset == preset) return;
        if (Resources.MergedDictionaries.Count == 0 || _dark != dark)
        {
            string theme = dark ? "Dark" : "Light";
            Resources.MergedDictionaries.Clear();
            Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.{theme}.xaml")
            });
        }
        _dark = dark;
        _preset = preset;
        _ink.Color = dark ? Colors.White : Color.FromRgb(29, 29, 33);
        _secondary.Color = dark ? Color.FromRgb(214, 214, 218) : Color.FromRgb(64, 64, 68);
        _line.Color = dark ? Color.FromArgb(39, 255, 255, 255) : Color.FromArgb(34, 0, 0, 0);
        ApplyMaterial();
    }

    private void ApplyMaterial()
    {
        int material = _preset switch
        {
            BackdropPreference.Mica => 2,
            BackdropPreference.MicaAlt => 4,
            _ => 3
        };
        NativeMaterial = 0;
        if (_handle != IntPtr.Zero && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
        {
            SetDwmAttribute(_handle, ImmersiveDarkMode, _dark ? 1 : 0);
            SetDwmAttribute(_handle, CornerPreference, 2); // DWMWCP_ROUND
            var margins = new FrameMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            if (!SystemParameters.HighContrast && DwmExtendFrameIntoClientArea(_handle, in margins) >= 0 &&
                HwndSource.FromHwnd(_handle)?.CompositionTarget is { } target)
                target.BackgroundColor = Colors.Transparent;
            if (SetDwmAttribute(_handle, SystemBackdropType, SystemParameters.HighContrast ? 1 : material) >= 0
                && !SystemParameters.HighContrast)
                NativeMaterial = material;
        }

        _surface.Background = new SolidColorBrush(NativeMaterial == 0
            ? SystemParameters.HighContrast ? SystemColors.WindowColor : _dark ? Color.FromRgb(37, 37, 42) : Color.FromRgb(249, 249, 250)
            : (_preset, _dark) switch
            {
                (BackdropPreference.Blur, true) => Color.FromArgb(16, 15, 16, 21),
                (BackdropPreference.Blur, false) => Color.FromArgb(20, 255, 255, 255),
                (BackdropPreference.Acrylic, true) => Color.FromArgb(104, 21, 23, 28),
                (BackdropPreference.Acrylic, false) => Color.FromArgb(110, 250, 250, 252),
                _ => Colors.Transparent
            });
        if (SystemParameters.HighContrast)
        {
            _ink.Color = SystemColors.WindowTextColor;
            _secondary.Color = SystemColors.WindowTextColor;
            _line.Color = SystemColors.WindowTextColor;
        }
    }

    private void ResizeToContent()
    {
        if (_handle == IntPtr.Zero || _closing) return;
        _surface.Measure(new Size(MenuWidth, double.PositiveInfinity));
        uint dpi = Native.GetDpiForWindow(_handle);
        double scale = dpi == 0 ? 1 : dpi / 96.0;
        int width = (int)Math.Ceiling(MenuWidth * scale);
        int height = Math.Min((int)Math.Ceiling(_surface.DesiredSize.Height * scale), (int)_workArea.Height);
        var (x, y) = MenuPosition(width, height);
        Native.SetWindowPos(_handle, IntPtr.Zero, x, y, width, height, Native.NoZOrder | Native.NoActivate);
    }

    private (int X, int Y) MenuPosition(int width, int height)
    {
        double x, y;
        if (_activeGroup is not null)
        {
            x = _groupTop.X;
            y = _groupTop.Y;
        }
        else
        {
            x = _anchor.X + width <= _workArea.Right ? _anchor.X : _anchor.X - width;
            y = _anchor.Y + height <= _workArea.Bottom ? _anchor.Y : _anchor.Y - height;
        }
        x = Math.Clamp(x, _workArea.Left, Math.Max(_workArea.Left, _workArea.Right - width));
        y = Math.Clamp(y, _workArea.Top, Math.Max(_workArea.Top, _workArea.Bottom - height));
        return ((int)x, (int)y);
    }

    private void CaptureOutsideClicks()
    {
        if (!_closing && IsActive && IsVisible && Mouse.Captured is null)
            Mouse.Capture(this, CaptureMode.SubTree);
    }

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    private void ShowRoot()
    {
        var previousGroup = _activeGroup;
        _activeGroup = null;
        _items.Children.Clear();
        Button? returnFocus = null;
        foreach (var entry in _entries)
        {
            if (entry is null) AddSeparator();
            else
            {
                var row = AddRow(entry);
                if (ReferenceEquals(entry, previousGroup)) returnFocus = row;
            }
        }
        ResizeToContent();
        if (previousGroup is null) return;
        UpdateLayout();
        _scroll.ScrollToVerticalOffset(_rootScrollOffset);
        (returnFocus ?? (Button)_items.Children[0]).Focus();
        PlayTransition(-6);
    }

    private void ShowGroup(MenuEntry group, Button trigger)
    {
        // The back row takes the trigger's place when the shorter page
        // replaces the root menu. Keep the original click for returning.
        var top = _surface.PointToScreen(new Point(0, 0));
        var rowTop = trigger.PointToScreen(new Point(0, 0));
        var firstRow = _surface.PointToScreen(new Point(0, _surface.Padding.Top));
        _groupTop = new Point(top.X, rowTop.Y - (firstRow.Y - top.Y));
        _activeGroup = group;
        _rootScrollOffset = _scroll.VerticalOffset;
        _items.Children.Clear();
        var back = AddRow(new MenuEntry(group.Label, "\uE72B"), ShowRoot);
        AddSeparator();
        foreach (var entry in group.Children!) AddRow(entry);
        ResizeToContent();
        UpdateLayout();
        _scroll.ScrollToTop();
        back.Focus();
        PlayTransition(6);
    }

    private void PlayTransition(double offset)
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast) return;
        // Move the menu rows a few DIPs. The HWND and its DWM backdrop are
        // already at their final position when the new content fades in.
        var slide = new DoubleAnimation(offset, 0, TransitionDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        var fade = new DoubleAnimation(.35, 1, TransitionDuration) { FillBehavior = FillBehavior.Stop };
        _pageOffset.BeginAnimation(TranslateTransform.XProperty, slide, HandoffBehavior.SnapshotAndReplace);
        _items.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
    }

    private void AddSeparator() => _items.Children.Add(new Border
    {
        Height = 1,
        Background = _line,
        Margin = new Thickness(4, 3, 4, 3)
    });

    private Button AddRow(MenuEntry entry, Action? navigate = null)
    {
        var row = new Grid { Width = ContentWidth };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(25) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = entry.Glyph,
            FontFamily = Icons,
            FontSize = 14,
            Foreground = _ink,
            VerticalAlignment = VerticalAlignment.Center
        });
        var label = new TextBlock { Text = entry.Label, Foreground = _ink, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        if (entry.Children is not null)
        {
            var arrow = new TextBlock
            {
                Text = "\uE76C",
                Foreground = _secondary,
                FontFamily = Icons,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(arrow, 2);
            row.Children.Add(arrow);
        }
        var button = new Button
        {
            Content = row,
            Height = 32,
            Padding = new Thickness(9, 0, 9, 0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(button, entry.Label);
        button.Click += (_, _) =>
        {
            if (navigate is not null) navigate();
            else if (entry.Children is not null) ShowGroup(entry, button);
            else
            {
                Dismiss();
                entry.Command?.Invoke();
            }
        };
        _items.Children.Add(button);
        return button;
    }

    private void OnMenuKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Dismiss();
            e.Handled = true;
        }
        else if (_activeGroup is not null && (e.Key is Key.Left or Key.Back))
        {
            ShowRoot();
            e.Handled = true;
        }
        else if (e.Key is Key.Up or Key.Down)
        {
            if (Keyboard.FocusedElement is FrameworkElement focused && IsKeyboardFocusWithin)
                focused.MoveFocus(new TraversalRequest(e.Key == Key.Down ? FocusNavigationDirection.Down : FocusNavigationDirection.Up));
            else
                ((Button)_items.Children[0]).Focus();
            e.Handled = true;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameMargins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr window, in FrameMargins margins);

    private static int SetDwmAttribute(IntPtr window, int attribute, int value) =>
        DwmSetWindowAttribute(window, attribute, ref value, sizeof(int));
}
