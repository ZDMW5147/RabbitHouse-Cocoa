using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Cocoa.Core;
using Microsoft.Win32;

namespace Cocoa.Settings;

internal sealed partial class MainWindow : Window
{
    private const int MinimumWindowWidth = 640;
    private const int MinimumWindowHeight = 480;
    private const double CompactModeThreshold = 950;
    private const double OpenPaneWidth = 204;
    private const double NavigationRailWidth = 48;
    private const double MinimalModeThreshold = 650;
    private const double RailNavigationTop = 46;
    private const double ProfileIconSize = 44;
    private const double ProfileTopMargin = 15;
    private const double ProfileBottomMargin = 22;
    private const double PaneIconTravel = (10 + 12) - (4 + 8);

    private static readonly DependencyProperty PaneRevealProperty = DependencyProperty.Register(
        nameof(PaneReveal), typeof(double), typeof(MainWindow),
        new PropertyMetadata(1.0, (window, e) => ((MainWindow)window).ApplyPaneReveal((double)e.NewValue)));

    private double PaneReveal => (double)GetValue(PaneRevealProperty);

    private readonly PetClient _client;
    private readonly string[] _args;
    private readonly GlassPalette _palette = new();

    private readonly Grid _chromeRoot = new();
    private readonly Grid _root = new();
    private readonly Grid _shell = new();
    private readonly ColumnDefinition _sidebarColumn = new() { Width = new GridLength(OpenPaneWidth) };
    private readonly Border _sidebar = new()
    {
        BorderThickness = new Thickness(0, 0, 1, 0),
        ClipToBounds = true
    };
    private readonly Grid _sidebarLayout = new();
    private readonly Border _scrim = new() { Visibility = Visibility.Collapsed };
    private readonly Button _paneToggle = new();
    private Grid _content = null!;
    private bool _minimalMode;
    private readonly StackPanel _navList = new();
    private readonly StackPanel _sidebarHeader = new();
    private readonly StackPanel _sidebarFooter = new();
    private readonly Dictionary<string, RadioButton> _navItems = new();

    private readonly StackPanel _page = new() { Margin = new Thickness(0, 0, 14, 20) };
    private readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly StackPanel _titles = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TranslateTransform _pageShift = new(), _titleShift = new();
    private int _completedTransitions;
    private int _sectionIndex;

    private readonly TextBlock _title = new(), _subtitle = new(), _liveAction = new(), _liveReason = new(), _status = new();
    private readonly TextBlock _brandLabel = new() { Text = "心爱的小屋", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _messageTitle = new(), _messageBody = new();
    private readonly Border _messageBar = new() { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 14, 12), Visibility = Visibility.Collapsed };

    private readonly GlassToggleSwitch _bubbleToggle = new() { MinWidth = 44 };
    private readonly GlassComboBox _theme = new() { Width = 150 };
    private readonly Button _restoreButton;
    private readonly Button _maximizeButton;
    private Button? _pauseButton;
    private GlassComboBox? _backdropChoice;
    private GlassComboBox? _screenChoice;

    private readonly Dictionary<string, ProgressBar> _bars = new();
    private readonly Dictionary<string, TextBlock> _numbers = new();
    private StackPanel? _history;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _resizeTransition = new();
    private (IntPtr Command, IntPtr Parameter)? _queuedResize;
    private bool _sendingResizeCommand;
    private bool _resizeTintVisible;
    private readonly DispatcherTimer _sliderSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly SemaphoreSlim _saveGate = new(1);
    private readonly BitmapImage _appIcon;
    private readonly BitmapImage _portrait;
    private readonly List<Action<PetSettings>> _syncControls = [];
    private IReadOnlyList<PetEvent> _displayedEvents = Array.Empty<PetEvent>();

    private PetSnapshot _snapshot = new();
    private PetSettings _settings = new();
    private IntPtr _hwnd;
    private double _dpiScale = 1.0;
    private int _minWidthPx = MinimumWindowWidth;
    private int _minHeightPx = MinimumWindowHeight;
    private BackdropPreference? _activeBackdrop;
    private int _nativeMaterial;
    private string _activeController = "None";
    private bool _dark;
    private bool _compactMode;
    private bool _paneOpen = true;
    private bool _paneAnimating;
    private int _paneMotionVersion;
    private readonly TranslateTransform _paneShift = new();
    private readonly TranslateTransform _railShift = new();
    private bool _loading = true, _polling, _closed, _ready;
    private int _pendingSaves;
    private long _settingsRevision;
    private string _section = "home";

    private Brush Ink => _palette.InkBrush;
    private Brush Muted => _palette.MutedBrush;
    private Brush Card => _palette.CardBrush;
    private Brush Stroke => _palette.StrokeBrush;

    public MainWindow(string pipeName, string[] args)
    {
        _client = new PetClient(pipeName);
        _args = args;
        Title = "心爱的小屋 · Rabbit House";
        FontFamily = (FontFamily)Application.Current.Resources["GlassFont"];
        Background = Brushes.Transparent;
        AllowsTransparency = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        WindowStartupLocation = WindowStartupLocation.Manual;

        _dark = ResolveIsDark(_settings.Theme);
        if (Application.Current is SettingsApplication app)
            app.ApplyFluentTheme(_dark);

        _palette.Apply(_settings.Backdrop, _dark, false);
        _palette.SyncResources(Resources);
        _appIcon = LoadAssetBitmap("app-icon.png", decodeWidth: 80);
        _portrait = LoadAssetBitmap("cocoa.png", decodeHeight: 300);
        string iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "assets", "cocoa.ico");
        if (File.Exists(iconPath))
            Icon = BitmapFrame.Create(new Uri(iconPath, UriKind.Absolute));

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 46,
            GlassFrameThickness = WindowChrome.GlassFrameCompleteThickness,
            ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false
        });

        _chromeRoot.Background = _palette.ContentBrush;
        _chromeRoot.Children.Add(_root);
        Content = _chromeRoot;
        _restoreButton = BuildRestoreButton();
        _maximizeButton = BuildCaptionButton("\uE922", "最大化或还原", ToggleMaximize);
        BuildWindowShell();
        ApplyPalette();

        StateChanged += (_, _) =>
        {
            bool maximized = WindowState == WindowState.Maximized;
            _chromeRoot.Margin = maximized ? new Thickness(7) : new Thickness(0);
            _maximizeButton.Content = maximized ? "\uE923" : "\uE922";
        };

        SourceInitialized += OnSourceInitialized;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        _timer.Tick += async (_, _) => await Poll();
        _resizeTransition.Tick += AdvanceResizeTransition;
        _sliderSaveTimer.Tick += async (_, _) => { _sliderSaveTimer.Stop(); await Save(); };

        Loaded += async (_, _) =>
        {
            SelectNav("home");
            await Poll();
            _timer.Start();
            bool frontendOnly = _args.Contains("--qa-frontend");
            if (_args.Contains("--qa-outfits"))
                await RunOutfitQa(_args.Last());
            else if (frontendOnly || _args.Contains("--qa"))
                await RunQa(_args.Last(), frontendOnly);
        };

        Closed += (_, _) =>
        {
            _closed = true;
            StopPageMotion();
            ResetPaneMotion();
            _timer.Stop();
            _resizeTransition.Stop();
            _sliderSaveTimer.Stop();
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _theme.DisposeDropdown();
            _backdropChoice?.DisposeDropdown();
            _screenChoice?.DisposeDropdown();
        };
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);

        _dpiScale = BackdropHost.DpiScale(_hwnd);
        var area = BackdropHost.GetWorkArea(_hwnd);
        UpdateMinimumPixels(area, _dpiScale);

        int w = Math.Max(_minWidthPx, Math.Min((int)(1080 * _dpiScale), area.Width - 60));
        int h = Math.Max(_minHeightPx, Math.Min((int)(760 * _dpiScale), area.Height - 60));
        int x = area.Left + (area.Width - w) / 2;
        int y = area.Top + (area.Height - h) / 2;
        BackdropHost.MoveAndResize(_hwnd, x, y, w, h);
        ApplyBackdrop(_settings.Backdrop, force: true);
        // WindowChrome's caption-button option only changes hit testing. Keep the
        // native window style for resize transitions, and hide its drawn caption.
        BackdropHost.HideNativeCaption(_hwnd);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case BackdropHost.WmNcPaint:
                // The WPF shell owns the frame. DefWindowProc can paint a legacy
                // caption when DWM non-client rendering is disabled.
                handled = true;
                return IntPtr.Zero;
            case BackdropHost.WmNcActivate when !BackdropHost.IsMinimized(hwnd):
                // Let the focus change finish without asking Windows to repaint its caption.
                handled = true;
                return new IntPtr(1);
            case BackdropHost.WmSystemCommand:
                handled = QueueResizeTransition(wParam, lParam);
                break;
            case BackdropHost.WmGetMinMaxInfo:
            {
                var mmi = Marshal.PtrToStructure<BackdropHost.MinMaxInfo>(lParam);
                var area = BackdropHost.GetWorkArea(hwnd);
                UpdateMinimumPixels(area, BackdropHost.DpiScale(hwnd));
                mmi.MinTrackSize.X = _minWidthPx;
                mmi.MinTrackSize.Y = _minHeightPx;
                mmi.MaxPosition.X = 0;
                mmi.MaxPosition.Y = 0;
                mmi.MaxSize.X = area.Width;
                mmi.MaxSize.Y = area.Height;
                Marshal.StructureToPtr(mmi, lParam, true);
                handled = true;
                break;
            }
            case BackdropHost.WmWindowPosChanging:
            {
                var wp = Marshal.PtrToStructure<BackdropHost.WindowPos>(lParam);
                if ((wp.Flags & 0x0001) == 0 && (wp.Cx > 0 || wp.Cy > 0))
                {
                    var area = BackdropHost.GetWorkArea(hwnd);
                    UpdateMinimumPixels(area, BackdropHost.DpiScale(hwnd));
                    bool clamped = false;
                    if (wp.Cx < _minWidthPx) { wp.Cx = _minWidthPx; clamped = true; }
                    if (wp.Cy < _minHeightPx) { wp.Cy = _minHeightPx; clamped = true; }
                    if (clamped) Marshal.StructureToPtr(wp, lParam, true);
                }
                break;
            }
            case BackdropHost.WmDpiChanged:
            {
                uint newDpi = (uint)(wParam.ToInt64() & 0xFFFF);
                if (newDpi > 0)
                {
                    _dpiScale = newDpi / 96.0;
                    UpdateMinimumPixels(BackdropHost.GetWorkArea(hwnd), _dpiScale);
                }
                break;
            }
        }
        return IntPtr.Zero;
    }

    private void UpdateMinimumPixels(BackdropHost.RectPx area, double scale)
    {
        _dpiScale = scale;
        _minWidthPx = Math.Min((int)Math.Ceiling(MinimumWindowWidth * scale), area.Width);
        _minHeightPx = Math.Min((int)Math.Ceiling(MinimumWindowHeight * scale), area.Height);
        MinWidth = _minWidthPx / scale;
        MinHeight = _minHeightPx / scale;
    }

    private void BuildWindowShell()
    {
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Background = Brushes.Transparent;

        // Custom Glass Titlebar
        var titleBar = new Grid();
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(22, 0, 0, 0)
        };
        _paneToggle.Content = "\uE700";
        _paneToggle.FontFamily = (FontFamily)Application.Current.Resources["GlassIconFont"];
        _paneToggle.FontSize = 14;
        _paneToggle.Width = 34;
        _paneToggle.Height = 30;
        _paneToggle.Margin = new Thickness(7, 8, 0, 0);
        _paneToggle.HorizontalAlignment = HorizontalAlignment.Left;
        _paneToggle.VerticalAlignment = VerticalAlignment.Top;
        _paneToggle.Background = Brushes.Transparent;
        _paneToggle.BorderThickness = new Thickness(0);
        _paneToggle.Foreground = Ink;
        _paneToggle.Cursor = Cursors.Hand;
        _paneToggle.Style = (Style)Application.Current.Resources["GlassPaneToggleStyle"];
        _paneToggle.Focusable = true;
        _paneToggle.ToolTip = "打开或收起导航栏";
        Grid.SetColumnSpan(_paneToggle, 2);
        Panel.SetZIndex(_paneToggle, 11);
        AutomationProperties.SetName(_paneToggle, "打开或收起导航栏");
        _paneToggle.Click += (_, _) => SetPaneOpen(!_paneOpen);

        var icon = new Image
        {
            Source = _appIcon,
            Width = 22,
            Height = 22,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(4, 0, 9, 0)
        };
        leftBar.Children.Add(icon);
        _brandLabel.Foreground = Ink;
        leftBar.Children.Add(_brandLabel);
        titleBar.Children.Add(leftBar);

        var captionButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        captionButtons.Children.Add(BuildCaptionButton("\uE921", "最小化", () => WindowState = WindowState.Minimized));
        captionButtons.Children.Add(_maximizeButton);
        captionButtons.Children.Add(BuildCaptionButton("\uE8BB", "关闭", Close, isClose: true));
        Grid.SetColumn(captionButtons, 1);
        titleBar.Children.Add(captionButtons);
        _root.Children.Add(titleBar);

        // Main Split Shell: Sidebar + Content
        _shell.ColumnDefinitions.Add(_sidebarColumn);
        _shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_shell, 1);
        _root.Children.Add(_shell);
        _shell.Children.Add(_paneToggle);

        // Content Area
        var content = _content = new Grid { Margin = new Thickness(24, 14, 10, 12), MaxWidth = 1080 };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var heading = new Grid { Margin = new Thickness(0, 0, 14, 16) };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        heading.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _titles.RenderTransform = _titleShift;
        _title.FontSize = 30;
        _title.TextWrapping = TextWrapping.Wrap;
        _title.Foreground = Ink;
        _title.FontWeight = FontWeights.Normal;
        AutomationProperties.SetHeadingLevel(_title, AutomationHeadingLevel.Level1);
        _titles.Children.Add(_title);

        _subtitle.FontSize = 12;
        _subtitle.TextWrapping = TextWrapping.Wrap;
        _subtitle.Foreground = Muted;
        _subtitle.Margin = new Thickness(0, 4, 0, 0);
        _titles.Children.Add(_subtitle);
        heading.Children.Add(_titles);

        _theme.Items.Add("跟随系统");
        _theme.Items.Add("浅色");
        _theme.Items.Add("深色");
        _theme.SelectedIndex = 0;
        AutomationProperties.SetName(_theme, "界面主题");
        _theme.SelectionChanged += async (_, _) =>
        {
            if (_loading) return;
            _settings.Theme = (ThemePreference)_theme.SelectedIndex;
            ApplyTheme();
            await Save();
        };

        var themes = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 0, 0, 0) };
        var themeCaption = Text("界面主题", 11, muted: true);
        themeCaption.Margin = new Thickness(0, 0, 0, 4);
        themes.Children.Add(themeCaption);
        themes.Children.Add(_theme);
        Grid.SetColumn(themes, 1);
        heading.Children.Add(themes);
        content.Children.Add(heading);

        BuildMessageBar();
        Grid.SetRow(_messageBar, 1);
        content.Children.Add(_messageBar);

        _page.RenderTransform = _pageShift;
        _scroll.Content = _page;
        Grid.SetRow(_scroll, 2);
        content.Children.Add(_scroll);
        Grid.SetColumn(content, 1);
        _shell.Children.Add(content);

        // Scrim for compact overlay drawer
        _scrim.Background = new SolidColorBrush(Color.FromArgb(72, 0, 0, 0));
        _scrim.MouseLeftButtonDown += (_, _) => SetPaneOpen(false);
        Grid.SetColumnSpan(_scrim, 2);
        Panel.SetZIndex(_scrim, 9);
        _shell.Children.Add(_scrim);

        // Sidebar
        _sidebar.RenderTransform = _paneShift;
        _sidebar.Background = _palette.PaneBrush;
        _sidebar.BorderBrush = _palette.DividerBrush;
        Panel.SetZIndex(_sidebar, 10);

        _navList.RenderTransform = _railShift;
        _sidebarLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _sidebarLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _sidebarLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var profile = new Grid { Margin = new Thickness(58, ProfileTopMargin, 10, ProfileBottomMargin) };
        profile.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        profile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        profile.Children.Add(new Border
        {
            Width = ProfileIconSize, Height = ProfileIconSize, CornerRadius = new CornerRadius(13),
            Background = _palette.HeroFillBrush,
            BorderBrush = _palette.HeroOutlineBrush,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 10, 0),
            Child = new Image { Source = _appIcon, Width = 32, Height = 32, Stretch = Stretch.Uniform }
        });
        var profileName = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var cocoaName = Text("保登心爱", 15, semi: true);
        cocoaName.Margin = new Thickness(0, 0, 0, 2);
        profileName.Children.Add(cocoaName);
        profileName.Children.Add(Text("Rabbit House", 11, muted: true));
        Grid.SetColumn(profileName, 1);
        profileName.VerticalAlignment = VerticalAlignment.Center;
        profile.Children.Add(profileName);
        _sidebarHeader.Children.Add(profile);
        _sidebarLayout.Children.Add(_sidebarHeader);

        foreach (var (id, label, glyph) in new[]
        {
            ("home", "陪伴日常", "\uE80F"),
            ("interact", "互动与点心", "\uE8E1"),
            ("gallery", "动作图鉴", "\uE768"),
            ("mood", "她的小心思", "\uEB51"),
            ("appearance", "外观与运行", "\uE713"),
            ("about", "关于", "\uE946")
        })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)Application.Current.Resources["GlassIconFont"],
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 11, 0)
            });
            row.Children.Add(new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center
            });
            var navBtn = new RadioButton
            {
                Style = (Style)Application.Current.Resources["GlassNavItemStyle"],
                GroupName = "sidebar-nav",
                Tag = id,
                Content = row,
                ToolTip = label
            };
            AutomationProperties.SetName(navBtn, label);
            navBtn.Checked += (_, _) => OnNavSelected(id);
            _navItems[id] = navBtn;
            _navList.Children.Add(navBtn);
        }
        Grid.SetRow(_navList, 1);
        _sidebarLayout.Children.Add(_navList);

        _sidebarFooter.Margin = new Thickness(16, 0, 16, 21);
        _restoreButton.Margin = new Thickness(0, 0, 0, 8);
        _sidebarFooter.Children.Add(_restoreButton);
        _status.Text = "正在连接…";
        _status.FontSize = 12;
        _status.Foreground = Ink;
        _status.TextWrapping = TextWrapping.Wrap;
        _sidebarFooter.Children.Add(_status);
        Grid.SetRow(_sidebarFooter, 2);
        _sidebarLayout.Children.Add(_sidebarFooter);

        _sidebar.Child = _sidebarLayout;
        _shell.Children.Add(_sidebar);

        heading.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 520;
            bool stackTheme = e.NewSize.Width < 290;
            Grid.SetColumn(themes, stackTheme ? 0 : 1);
            Grid.SetRow(themes, stackTheme ? 1 : 0);
            themes.Margin = stackTheme ? new Thickness(0, 10, 0, 0) : new Thickness(16, 0, 0, 0);
            themes.HorizontalAlignment = stackTheme ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            _title.FontSize = compact ? 24 : 30;
            _theme.Width = compact ? 114 : 150;
        };

        SizeChanged += (_, _) => UpdateResponsiveShell();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !_compactMode || !_paneOpen) return;
            SetPaneOpen(false);
            _paneToggle.Focus();
            e.Handled = true;
        };

        _bubbleToggle.Toggled += async (_, _) =>
        {
            if (_loading) return;
            _settings.Bubbles = _bubbleToggle.IsOn;
            await Save();
        };
    }

    private void BuildMessageBar()
    {
        _messageBar.Background = _palette.WarnFillBrush;
        _messageBar.BorderBrush = _palette.WarnBorderBrush;

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var warnGlyph = new TextBlock
        {
            Text = "\uE7BA",
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFont"],
            FontSize = 15,
            Foreground = Ink,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 10, 0)
        };
        row.Children.Add(warnGlyph);

        var copy = new StackPanel();
        _messageTitle.FontSize = 13;
        _messageTitle.FontWeight = FontWeights.SemiBold;
        _messageTitle.Foreground = Ink;
        _messageBody.FontSize = 12;
        _messageBody.Foreground = Muted;
        _messageBody.TextWrapping = TextWrapping.Wrap;
        _messageBody.Margin = new Thickness(0, 2, 0, 0);
        copy.Children.Add(_messageTitle);
        copy.Children.Add(_messageBody);
        Grid.SetColumn(copy, 1);
        row.Children.Add(copy);

        var dismiss = new Button
        {
            Content = "\uE711",
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFont"],
            FontSize = 11,
            Width = 26,
            Height = 26,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Ink,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Top
        };
        AutomationProperties.SetName(dismiss, "关闭提示");
        dismiss.Click += (_, _) => _messageBar.Visibility = Visibility.Collapsed;
        Grid.SetColumn(dismiss, 2);
        row.Children.Add(dismiss);

        _messageBar.Child = row;
    }

    private void ShowMessage(bool open, string title = "", string message = "")
    {
        _messageTitle.Text = title;
        _messageBody.Text = message;
        _messageBar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateResponsiveShell()
    {
        bool minimal = ActualWidth > 0 && ActualWidth < MinimalModeThreshold;
        bool compact = ActualWidth > 0 && ActualWidth < CompactModeThreshold;
        bool changeMode = _compactMode != compact;
        bool changeRail = _minimalMode != minimal;
        _compactMode = compact;
        _minimalMode = minimal;
        if (changeMode) _paneOpen = !compact;
        if (changeMode || changeRail) ResetPaneMotion();
        ApplyPaneLayout();
    }

    private void SetPaneOpen(bool open)
    {
        if (_paneOpen == open) return;
        double from = PaneReveal;
        double to = open ? 1 : 0;
        _paneOpen = open;
        double travel = Math.Abs(to - from);

        if (!IsLoaded || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast || travel < .001)
        {
            ResetPaneMotion();
            ApplyPaneLayout();
            return;
        }

        int version = ++_paneMotionVersion;
        _paneAnimating = true;
        ApplyPaneLayout();
        int duration = Math.Max(90, (int)((open ? 225 : 195) * travel));
        var easing = open ? new KeySpline(.18, .72, .24, 1) : new KeySpline(.35, .06, .25, 1);
        var slide = PageMotion(from, to, easing, duration);
        slide.FillBehavior = FillBehavior.HoldEnd;
        slide.Completed += (_, _) =>
        {
            if (_paneMotionVersion != version) return;
            ResetPaneMotion();
            ApplyPaneLayout();
        };
        BeginAnimation(PaneRevealProperty, slide);
    }

    private void ResetPaneMotion()
    {
        _paneMotionVersion++;
        _paneAnimating = false;
        SetValue(PaneRevealProperty, _paneOpen ? 1.0 : 0.0);
        BeginAnimation(PaneRevealProperty, null);
    }

    private void ApplyPaneReveal(double progress)
    {
        double railWidth = _minimalMode ? 0 : NavigationRailWidth;
        _sidebarColumn.Width = new GridLength(_compactMode ? railWidth :
            NavigationRailWidth + (OpenPaneWidth - NavigationRailWidth) * progress);
        _paneShift.X = _compactMode && _paneAnimating ? (railWidth - OpenPaneWidth) * (1 - progress) : 0;
        _scrim.Opacity = _compactMode ? progress : 0;

        // Move the expanded nav rows onto the rail positions before its layout takes over.
        double railTravel = !_compactMode && _paneAnimating ? 1 - progress : 0;
        const double iconTravelY = ProfileTopMargin + ProfileIconSize + ProfileBottomMargin - RailNavigationTop;
        _railShift.X = -PaneIconTravel * railTravel;
        _railShift.Y = -iconTravelY * railTravel;
        _sidebarHeader.Opacity = _sidebarFooter.Opacity = 1 - railTravel;
    }

    private void ApplyPaneLayout()
    {
        bool panelVisible = _paneOpen || _paneAnimating;
        bool railVisible = !_minimalMode && !panelVisible;
        bool overlay = _compactMode && panelVisible;
        bool movingInline = !_compactMode && _paneAnimating;
        _content.Margin = _minimalMode ? new Thickness(16, 48, 10, 12) : new Thickness(24, 15, 10, 12);

        Grid.SetColumnSpan(_sidebar, overlay ? 2 : 1);
        _sidebar.HorizontalAlignment = overlay ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        _sidebar.Width = overlay ? OpenPaneWidth : double.NaN;
        _sidebarLayout.HorizontalAlignment = movingInline ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        _sidebarLayout.Width = movingInline ? OpenPaneWidth - _sidebar.BorderThickness.Right : double.NaN;
        _sidebar.Visibility = panelVisible || railVisible ? Visibility.Visible : Visibility.Collapsed;
        _sidebarHeader.Visibility = _sidebarFooter.Visibility = panelVisible ? Visibility.Visible : Visibility.Collapsed;
        _navList.Margin = railVisible ? new Thickness(0, RailNavigationTop, 0, 0) : new Thickness(0);
        foreach (var button in _navItems.Values)
        {
            if (button.Content is StackPanel row)
                row.Children[1].Visibility = railVisible ? Visibility.Collapsed : Visibility.Visible;
            button.Margin = railVisible ? new Thickness(4, 2, 4, 2) : new Thickness(10, 2, 10, 2);
            button.Padding = railVisible ? new Thickness(8, 0, 0, 0) : new Thickness(12, 0, 12, 0);
        }
        _scrim.Visibility = overlay ? Visibility.Visible : Visibility.Collapsed;
        _sidebar.IsHitTestVisible = _paneOpen || railVisible;
        _scrim.IsHitTestVisible = overlay && _paneOpen;
        _palette.UpdatePane(_dark, overlay, Resources);
        ApplyPaneReveal(PaneReveal);
    }

    private Button BuildCaptionButton(string glyph, string name, Action onClick, bool isClose = false)
    {
        var btn = new Button
        {
            Content = glyph,
            Style = (Style)Application.Current.Resources[isClose ? "GlassCloseButtonStyle" : "GlassCaptionButtonStyle"]
        };
        AutomationProperties.SetName(btn, name);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void ToggleMaximize()
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    private bool QueueResizeTransition(IntPtr wParam, IntPtr lParam)
    {
        int command = (int)(wParam.ToInt64() & 0xFFF0);
        if (command is not (BackdropHost.ScMaximize or BackdropHost.ScRestore))
        {
            if (_queuedResize is not null) RestoreResizeMaterial();
            return false;
        }

        bool changesSize = command == BackdropHost.ScMaximize
            ? WindowState == WindowState.Normal : WindowState == WindowState.Maximized;
        if (_sendingResizeCommand || !changesSize || !IsVisible ||
            !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            return false;

        if (_queuedResize is null)
        {
            if (!_resizeTintVisible)
            {
                // Give the live backdrop one composed frame before the system snapshots the window.
                var tint = _palette.ContentBrush.Color;
                _chromeRoot.Background = new SolidColorBrush(Color.FromRgb(tint.R, tint.G, tint.B));
                BackdropHost.ClearMaterialForResize(_hwnd);
                _resizeTintVisible = true;
            }
            _queuedResize = (wParam, lParam);
            StartResizeTimer(20);
        }
        return true;
    }

    private void AdvanceResizeTransition(object? sender, EventArgs e)
    {
        _resizeTransition.Stop();
        if (_queuedResize is not { } pending)
        {
            RestoreResizeMaterial();
            return;
        }

        _queuedResize = null;
        _sendingResizeCommand = true;
        try { BackdropHost.SendMessageW(_hwnd, BackdropHost.WmSystemCommand, pending.Command, pending.Parameter); }
        finally { _sendingResizeCommand = false; }
        if (!_closed) StartResizeTimer(270);
    }

    private void StartResizeTimer(int milliseconds)
    {
        _resizeTransition.Stop();
        _resizeTransition.Interval = TimeSpan.FromMilliseconds(milliseconds);
        _resizeTransition.Start();
    }

    private void RestoreResizeMaterial()
    {
        _resizeTransition.Stop();
        _queuedResize = null;
        _resizeTintVisible = false;
        _chromeRoot.Background = _palette.ContentBrush;
        ApplyBackdrop(_settings.Backdrop, force: true);
    }

    private static BitmapImage LoadAssetBitmap(string fileName, int decodeWidth = 0, int decodeHeight = 0)
    {
        string path = System.IO.Path.Combine(AppContext.BaseDirectory, "assets", fileName);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(path, UriKind.Absolute);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
        if (decodeHeight > 0) bmp.DecodePixelHeight = decodeHeight;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Accessibility)
            Dispatcher.BeginInvoke(ApplyTheme);
    }

    private static bool ResolveIsDark(ThemePreference theme) => theme switch
    {
        ThemePreference.Dark => true,
        ThemePreference.Light => false,
        _ => BackdropHost.IsSystemDark()
    };

    private void ApplyTheme()
    {
        _dark = ResolveIsDark(_settings.Theme);
        if (Application.Current is SettingsApplication app)
            app.ApplyFluentTheme(_dark);
        ApplyPalette();
        if (_hwnd != IntPtr.Zero && _activeBackdrop is { } preset)
            ApplyBackdrop(preset, force: true);
    }

    private void ApplyPalette()
    {
        var preset = _activeBackdrop ?? _settings.Backdrop;
        _palette.Apply(preset, _dark, _compactMode && (_paneOpen || _paneAnimating));
        _palette.SyncResources(Resources);

        var tint = GlassPalette.DropdownTint(preset, _dark);
        _theme.UseMaterial(preset, _dark, tint);
        _backdropChoice?.UseMaterial(preset, _dark, tint);
        _screenChoice?.UseMaterial(preset, _dark, tint);
    }

    private void ApplyBackdrop(BackdropPreference preset, bool force = false)
    {
        if (!force && _activeBackdrop == preset) return;
        _activeBackdrop = preset;
        if (_hwnd != IntPtr.Zero && !_resizeTintVisible)
        {
            var result = BackdropHost.ApplyBackdrop(_hwnd, preset, _dark);
            _nativeMaterial = result.NativeMaterial;
            _activeController = result.ControllerName;
        }
        ApplyPalette();
    }

    private void SelectNav(string section)
    {
        if (_navItems.TryGetValue(section, out var item))
        {
            if (item.IsChecked != true) item.IsChecked = true;
            else OnNavSelected(section);
        }
    }

    private void OnNavSelected(string section)
    {
        bool changed = section != _section;
        if (!changed && _page.Children.Count > 0) return;

        var order = new[] { "home", "interact", "gallery", "mood", "appearance", "about" };
        int nextIndex = Array.IndexOf(order, section);
        int direction = Math.Sign(nextIndex - _sectionIndex);
        string previousSection = _section;
        _sectionIndex = nextIndex;
        _section = section;

        if (_compactMode && _paneOpen)
            SetPaneOpen(false);

        if (changed) _scroll.ScrollToVerticalOffset(0);
        BuildPage();
        if (changed) AnimatePage(direction, previousSection);
    }

    private async Task Poll()
    {
        if (_polling || _closed || BackdropHost.IsMinimized(_hwnd)) return;
        _polling = true;
        try
        {
            long revision = _settingsRevision;
            var snapshot = await _client.Send(new());
            if (_closed) return;
            _snapshot = snapshot;
            if (revision == _settingsRevision && _pendingSaves == 0 && !_sliderSaveTimer.IsEnabled)
                SyncSettings(snapshot.Settings);
            UpdateState();
            if (_messageTitle.Text == "暂时没有连接到心爱")
                ShowMessage(false);
        }
        catch (Exception)
        {
            if (_closed) return;
            _status.Text = "正在重新连接";
            ShowMessage(true, "暂时没有连接到心爱", "请确认桌宠仍在运行，稍后会自动重新连接。");
        }
        finally { _polling = false; }
    }

    private void SyncSettings(PetSettings settings)
    {
        bool themeChanged = !_ready || settings.Theme != _settings.Theme;
        _loading = true;
        try
        {
            _settings = settings;
            _theme.SelectedIndex = (int)settings.Theme;
            if (themeChanged) ApplyTheme();
            ApplyBackdrop(settings.Backdrop);
            foreach (var sync in _syncControls) sync(settings);
            _ready = true;
        }
        finally { _loading = false; }
    }

    private async Task Save()
    {
        long revision = ++_settingsRevision;
        _pendingSaves++;
        await _saveGate.WaitAsync();
        try
        {
            if (_closed || revision != _settingsRevision) return;
            var snapshot = await _client.Send(new() { Command = "update", Settings = _settings });
            if (_closed || revision != _settingsRevision) return;
            _snapshot = snapshot;
            UpdateState();
            if (_messageTitle.Text == "设置尚未保存")
                ShowMessage(false);
        }
        catch (Exception)
        {
            if (_closed) return;
            ShowMessage(true, "设置尚未保存", "连接恢复后请再试一次。");
        }
        finally
        {
            _pendingSaves--;
            _saveGate.Release();
        }
    }

    private async Task Command(string command, ActionKind action = ActionKind.Idle, string value = "")
    {
        long revision = _settingsRevision;
        try
        {
            var snapshot = await _client.Send(new() { Command = command, Action = action, Value = value });
            if (_closed) return;
            _snapshot = snapshot;
            if (revision == _settingsRevision && _pendingSaves == 0 && !_sliderSaveTimer.IsEnabled)
                SyncSettings(snapshot.Settings);
            UpdateState();
            if (_messageTitle.Text == "心爱暂时没有回应")
                ShowMessage(false);
            if (command == "outfit")
            {
                if (snapshot.Error is { } problem)
                    ShowMessage(true, "暂时无法更换服装", problem);
                else if (_messageTitle.Text == "暂时无法更换服装")
                    ShowMessage(false);
            }
        }
        catch (Exception)
        {
            if (_closed) return;
            ShowMessage(true, "心爱暂时没有回应", "请稍后重试。");
        }
    }

    private void BuildPage()
    {
        StopPageMotion();
        _page.Opacity = 1;
        _titles.Opacity = 1;
        _pageShift.Y = 0;
        _titleShift.Y = 0;

        _theme.SetDropDownClosed();
        _backdropChoice?.SetDropDownClosed();
        _screenChoice?.SetDropDownClosed();

        foreach (var element in new FrameworkElement[] { _bubbleToggle, _liveAction, _liveReason })
            if (element.Parent is Panel parent) parent.Children.Remove(element);

        _page.Children.Clear();
        _bars.Clear();
        _numbers.Clear();
        _history = null;
        _syncControls.Clear();
        _displayedEvents = Array.Empty<PetEvent>();
        _pauseButton = null;
        _backdropChoice = null;
        _screenChoice = null;
        _outfitTiles.Clear();
        _galleryButtons.Clear();
        _galleryResume = null;

        switch (_section)
        {
            case "interact": BuildInteraction(); break;
            case "gallery": BuildGallery(); break;
            case "mood": BuildMood(); break;
            case "appearance": BuildAppearance(); break;
            case "about": BuildAbout(); break;
            default: BuildHome(); break;
        }
        UpdateState();
    }

    private void StopPageMotion()
    {
        _page.BeginAnimation(OpacityProperty, null);
        _titles.BeginAnimation(OpacityProperty, null);
        _pageShift.BeginAnimation(TranslateTransform.YProperty, null);
        _titleShift.BeginAnimation(TranslateTransform.YProperty, null);
    }

    private void AnimatePage(int direction, string? previousSection = null)
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast) return;
        var entrance = new KeySpline(.16, .72, .24, 1);
        var fade = PageMotion(direction == 0 ? .93 : .78, 1, entrance, 178, delay: 12);
        fade.Completed += (_, _) => _completedTransitions++;
        _page.BeginAnimation(OpacityProperty, fade);
        _pageShift.BeginAnimation(TranslateTransform.YProperty, PageMotion(direction * 10, 0, entrance, 178, delay: 12));
        _titles.BeginAnimation(OpacityProperty, PageMotion(direction == 0 ? .95 : .82, 1, entrance, 166));
        _titleShift.BeginAnimation(TranslateTransform.YProperty, PageMotion(direction * 6, 0, entrance, 166));

        if (direction != 0 && previousSection is not null && _sidebar.IsVisible && _paneOpen)
            AnimateSelectionIndicator(previousSection);
    }

    private void AnimateSelectionIndicator(string previousSection)
    {
        if (!_navItems.TryGetValue(previousSection, out var previous) ||
            !_navItems.TryGetValue(_section, out var current)) return;
        current.ApplyTemplate();
        if (current.Template.FindName("Pill", current) is not Border indicator) return;

        double previousY = previous.TranslatePoint(new Point(0, previous.ActualHeight / 2), _navList).Y;
        if (previous.Template.FindName("Pill", previous) is Border last)
            previousY += last.RenderTransform.Value.OffsetY;
        double currentY = current.TranslatePoint(new Point(0, current.ActualHeight / 2), _navList).Y;

        var stretch = new ScaleTransform();
        var shift = new TranslateTransform();
        var transforms = new TransformGroup();
        transforms.Children.Add(stretch);
        transforms.Children.Add(shift);
        indicator.RenderTransformOrigin = new Point(.5, .5);
        indicator.RenderTransform = transforms;

        var glide = new KeySpline(.32, 0, .20, 1);
        shift.BeginAnimation(TranslateTransform.YProperty, PageMotion(previousY - currentY, 0, glide, 210));
        var shape = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        shape.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.Zero));
        shape.KeyFrames.Add(new SplineDoubleKeyFrame(1.34, TimeSpan.FromMilliseconds(95), glide));
        shape.KeyFrames.Add(new SplineDoubleKeyFrame(1, TimeSpan.FromMilliseconds(210), glide));
        stretch.BeginAnimation(ScaleTransform.ScaleYProperty, shape);
    }

    private static DoubleAnimationUsingKeyFrames PageMotion(double from, double to, KeySpline easing,
        int duration, int delay = 0)
    {
        var motion = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, TimeSpan.Zero));
        if (delay > 0) motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, TimeSpan.FromMilliseconds(delay)));
        motion.KeyFrames.Add(new SplineDoubleKeyFrame(to, TimeSpan.FromMilliseconds(delay + duration), easing));
        return motion;
    }

    private void PageTitle(string title, string subtitle)
    {
        _title.Text = title;
        _subtitle.Text = subtitle;
        _subtitle.Visibility = subtitle.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void BuildAbout()
    {
        PageTitle("关于", "");
        var credits = new Grid();
        credits.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        credits.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        void AddCredit(string label, FrameworkElement value)
        {
            int row = credits.RowDefinitions.Count;
            credits.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var caption = Text(label, 13, muted: true);
            caption.VerticalAlignment = VerticalAlignment.Center;
            caption.Margin = new Thickness(0, row > 0 ? 10 : 0, 20, 0);
            value.Margin = new Thickness(0, row > 0 ? 10 : 0, 0, 0);
            Grid.SetRow(caption, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            credits.Children.Add(caption);
            credits.Children.Add(value);
        }

        const string profileUrl = "https://b23.tv/4vCEGtg";
        AddCredit("作者", Text("ZDMW5147", 14));

        var hyperlink = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(profileUrl))
        {
            NavigateUri = new Uri(profileUrl),
            Foreground = _palette.AccentBrush
        };
        hyperlink.RequestNavigate += (_, e) =>
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            e.Handled = true;
        };
        var linkBlock = new TextBlock { FontSize = 14, Padding = new Thickness(0, 4, 0, 4) };
        linkBlock.Inlines.Add(hyperlink);
        AutomationProperties.SetName(linkBlock, profileUrl);
        AddCredit("Bilibili", linkBlock);

        AddCredit("代码", Text("GPT-6.1 Sol Max\nGPT-6.2 Sol Max", 14));
        AddCredit("绘画", Text("Codex Image Gen", 14));
        _page.Children.Add(CardBox(credits));
    }

    private void BuildHome()
    {
        PageTitle("陪伴日常", "");
        _page.Children.Add(AddSectionGap(BuildStatusCard()));
        _page.Children.Add(AddSectionGap(SectionHeading("陪伴方式")));

        var modes = new ResponsiveCards(width => width >= 620 ? 3 : 1);
        var choices = new[]
        {
            (BehaviorMode.Quiet, "安静陪伴", "较少主动打扰", "\uE74F"),
            (BehaviorMode.Playful, "主动互动", "更常走动和互动", "\uE899"),
            (BehaviorMode.Autonomous, "自主决策", "按状态安排活动", "\uEB51")
        };

        foreach (var (mode, title, hint, glyph) in choices)
        {
            var radio = new RadioButton
            {
                Style = (Style)Application.Current.Resources["CompanionCardStyle"],
                GroupName = "companion",
                IsChecked = _settings.Mode == mode,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(12, 11, 12, 11),
                Background = Card,
                BorderBrush = Stroke,
                BorderThickness = new Thickness(1)
            };
            AutomationProperties.SetName(radio, title);

            var items = new Grid();
            items.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            items.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            items.Children.Add(new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(9),
                Background = Card, BorderBrush = Stroke, BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = (FontFamily)Application.Current.Resources["GlassIconFont"],
                    FontSize = 15,
                    Foreground = Ink,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });

            var copy = new StackPanel();
            var t = Text(title, 14, semi: true);
            t.Margin = new Thickness(0, 0, 0, 2);
            copy.Children.Add(t);
            copy.Children.Add(Text(hint, 12, muted: true));
            Grid.SetColumn(copy, 1);
            items.Children.Add(copy);
            radio.Content = items;

            radio.Checked += async (_, _) =>
            {
                if (_loading) return;
                _settings.Mode = mode;
                await Save();
            };
            _syncControls.Add(settings =>
            {
                if (settings.Mode == mode && radio.IsChecked != true) radio.IsChecked = true;
            });
            modes.Children.Add(radio);
        }
        modes.Reflow();
        _page.Children.Add(AddSectionGap(modes));
        _page.Children.Add(AddSectionGap(SliderCard("活动频率", "调整主动活动和邀请互动的频率。", .2, 2, s => s.Activity, v => _settings.Activity = v, v => $"{v:F1} ×")));
        _page.Children.Add(AddSectionGap(ToggleCard("对话气泡", "在桌面上显示心爱的简短想法。", s => s.Bubbles, v => _settings.Bubbles = v, _bubbleToggle)));
        _page.Children.Add(ToggleCard("全屏时自动隐藏", "退出游戏或视频全屏后会恢复。", s => s.HideOnFullscreen, v => _settings.HideOnFullscreen = v));
    }

    private Border BuildStatusCard()
    {
        var layout = new Grid { Margin = new Thickness(19, 13, 19, 13) };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var artColumn = new ColumnDefinition { Width = new GridLength(160) };
        layout.ColumnDefinitions.Add(artColumn);

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var caption = Text("当前动作", 12, muted: true);
        caption.Margin = new Thickness(0, 0, 0, 5);
        words.Children.Add(caption);

        _liveAction.FontSize = 26;
        _liveAction.FontWeight = FontWeights.SemiBold;
        _liveAction.Foreground = Ink;
        _liveAction.TextWrapping = TextWrapping.Wrap;
        _liveAction.Margin = new Thickness(0, 0, 0, 5);
        words.Children.Add(_liveAction);

        _liveReason.FontSize = 13;
        _liveReason.Foreground = Muted;
        _liveReason.TextWrapping = TextWrapping.Wrap;
        _liveReason.TextTrimming = TextTrimming.CharacterEllipsis;
        _liveReason.MaxHeight = 42;
        words.Children.Add(_liveReason);

        _pauseButton = Btn("暂停活动", async () => await Command("pause"));
        _pauseButton.HorizontalAlignment = HorizontalAlignment.Left;
        _pauseButton.Margin = new Thickness(0, 12, 0, 0);
        words.Children.Add(_pauseButton);
        layout.Children.Add(words);

        var illustration = new Grid { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        illustration.Children.Add(new Ellipse
        {
            Width = 124, Height = 124, Fill = _palette.PortraitHaloBrush
        });
        illustration.Children.Add(new Image { Source = _portrait, Width = 124, Height = 144, Stretch = Stretch.Uniform });
        Grid.SetColumn(illustration, 1);
        layout.Children.Add(illustration);

        layout.SizeChanged += (_, e) =>
        {
            bool showArt = e.NewSize.Width >= 420;
            artColumn.Width = new GridLength(showArt ? 160 : 0);
            illustration.Visibility = showArt ? Visibility.Visible : Visibility.Collapsed;
            illustration.Margin = showArt ? new Thickness(12, 0, 0, 0) : new Thickness(0);
        };

        return new Border
        {
            Child = layout,
            Background = _palette.HeroFillBrush,
            CornerRadius = new CornerRadius(16),
            BorderBrush = _palette.HeroOutlineBrush,
            BorderThickness = new Thickness(1)
        };
    }

    private void BuildInteraction()
    {
        PageTitle("互动与点心", "");
        var treats = new ResponsiveCards(width => width >= 470 ? 2 : 1);
        foreach (var (icon, title, command) in new[] { ("☕", "热咖啡", "food-coffee"), ("🍞", "松软面包", "food-bread") })
        {
            var p = new StackPanel();
            p.Children.Add(new Border
            {
                Width = 42,
                Height = 42,
                CornerRadius = new CornerRadius(12),
                Background = _palette.AccentSubtleBrush,
                BorderBrush = _palette.HeroOutlineBrush,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 10),
                Child = new TextBlock
                {
                    Text = icon,
                    FontFamily = new FontFamily("Segoe UI Emoji"),
                    FontSize = 20,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
            var tText = Text(title, 17, semi: true);
            tText.Margin = new Thickness(0, 0, 0, 10);
            p.Children.Add(tText);
            var send = Btn($"送{title}", async () => await Command(command), accent: true);
            send.HorizontalAlignment = HorizontalAlignment.Left;
            p.Children.Add(send);
            treats.Children.Add(CardBox(p, 16));
        }
        treats.Reflow();
        _page.Children.Add(AddSectionGap(treats));
        _page.Children.Add(AddSectionGap(SectionHeading("桌面互动")));
        _page.Children.Add(AddSectionGap(ToggleCard("腰侧挠痒", "点击腰侧会笑。按住太久会暂时躲开。", s => s.Tickling, v => _settings.Tickling = v)));
        _page.Children.Add(AddSectionGap(ToggleCard("绊倒反应", "走动时点击脚边会绊倒。", s => s.Tripping, v => _settings.Tripping = v)));
        _page.Children.Add(AddSectionGap(ToggleCard("主动接近光标", "好奇时会走近光标。", s => s.ChaseCursor, v => _settings.ChaseCursor = v)));
        _page.Children.Add(AddSectionGap(ToggleCard("屏幕边缘探头", "靠近边缘时会自己探头。也可以拖到左、右或下缘贴边。", s => s.EdgePeeking, v => _settings.EdgePeeking = v)));

        var edges = new StackPanel();
        var eHeading = Text("试播探头", 14, semi: true);
        eHeading.Margin = new Thickness(0, 0, 0, 10);
        edges.Children.Add(eHeading);
        var buttons = new ResponsiveCards(width => width >= 236 ? 3 : 1);
        foreach (var (label, command) in new[] { ("左侧", "peek-left"), ("右侧", "peek-right"), ("下方", "peek-bottom") })
        {
            var button = Btn(label, async () => await Command(command));
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            buttons.Children.Add(button);
        }
        buttons.Reflow();
        edges.Children.Add(buttons);
        _page.Children.Add(AddSectionGap(CardBox(edges)));

        var instructions = new TextBlock
        {
            Text = "头部 · 点击或按住轻抚\n腰侧 · 点击或按住挠痒\n胸前衣服 · 按住并移动，可以轻轻拎起\n贴在边缘时 · 悬停挥手，点击出来\n脚边 · 走动时点击可以绊倒\n右键 · 打开快捷菜单",
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 25,
            FontSize = 12,
            Foreground = Muted
        };
        _page.Children.Add(new Expander
        {
            Header = "怎么和心爱互动",
            Content = instructions,
            Style = (Style)Application.Current.Resources["GlassExpanderStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch
        });
    }

    private void BuildAppearance()
    {
        PageTitle("外观与运行", "");
        _page.Children.Add(AddSectionGap(SectionHeading("外观")));
        _page.Children.Add(AddSectionGap(BuildOutfitCard()));

        var materials = new Grid();
        materials.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        materials.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        materials.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        materials.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var materialLabel = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        var matTitle = Text("窗口背景", 14, semi: true);
        matTitle.Margin = new Thickness(0, 0, 0, 4);
        materialLabel.Children.Add(matTitle);
        materialLabel.Children.Add(Text("Blur 和 Acrylic 显示窗后模糊，Mica 系列从桌面壁纸取色。", 11, muted: true));
        materials.Children.Add(materialLabel);

        var selector = new GlassComboBox
        {
            ItemsSource = Enum.GetNames<BackdropPreference>(),
            SelectedIndex = (int)_settings.Backdrop,
            MinWidth = 140,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(selector, "窗口背景");
        selector.SelectionChanged += async (_, _) =>
        {
            if (_loading || selector.SelectedIndex < 0) return;
            _settings.Backdrop = (BackdropPreference)selector.SelectedIndex;
            ApplyBackdrop(_settings.Backdrop);
            await Save();
        };
        Grid.SetColumn(selector, 1);
        materials.Children.Add(selector);

        materials.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 380;
            Grid.SetRow(selector, narrow ? 1 : 0);
            Grid.SetColumn(selector, narrow ? 0 : 1);
            selector.Margin = narrow ? new Thickness(0, 10, 0, 0) : new Thickness(0);
            materialLabel.Margin = narrow ? new Thickness(0) : new Thickness(0, 0, 16, 0);
        };

        _backdropChoice = selector;
        selector.UseMaterial(_activeBackdrop ?? _settings.Backdrop, _dark,
            GlassPalette.DropdownTint(_activeBackdrop ?? _settings.Backdrop, _dark));
        _syncControls.Add(settings => selector.SelectedIndex = (int)settings.Backdrop);
        _page.Children.Add(AddSectionGap(CardBox(materials, 16)));

        _page.Children.Add(AddSectionGap(SliderCard("角色大小", "调整桌面角色的显示比例。", .6, 1.8, s => s.Scale, v => _settings.Scale = v, v => $"{v:P0}")));
        _page.Children.Add(AddSectionGap(ToggleCard("对话气泡", "在桌面上显示心爱的简短想法。", s => s.Bubbles, v => _settings.Bubbles = v, _bubbleToggle)));
        _page.Children.Add(AddSectionGap(SectionHeading("桌面与启动")));
        _page.Children.Add(AddSectionGap(ToggleCard("总在最前面", "让心爱显示在其他普通窗口前面。", s => s.Topmost, v => _settings.Topmost = v)));
        _page.Children.Add(AddSectionGap(ToggleCard("记住位置", "下次打开时回到上次停留的位置。", s => s.RememberPosition, v => _settings.RememberPosition = v)));
        _page.Children.Add(AddSectionGap(ToggleCard("登录后自动启动", "登录 Windows 后自动打开桌宠。", s => s.StartWithWindows, v => _settings.StartWithWindows = v)));
        _page.Children.Add(BuildScreenCard());
    }

    private Border BuildScreenCard()
    {
        var screen = new GlassComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "默认屏幕",
            DisplayMemberPath = nameof(ScreenInfo.Label),
            SelectedValuePath = nameof(ScreenInfo.Device)
        };
        AutomationProperties.SetName(screen, "陪伴的屏幕");
        _screenChoice = screen;
        screen.UseMaterial(_activeBackdrop ?? _settings.Backdrop, _dark,
            GlassPalette.DropdownTint(_activeBackdrop ?? _settings.Backdrop, _dark));

        IReadOnlyList<ScreenInfo> displayed = [];
        void SyncScreen(PetSettings settings)
        {
            var screens = _snapshot.Screens;
            if (!screens.Select(s => (s.Device, s.Label)).SequenceEqual(displayed.Select(s => (s.Device, s.Label))))
            {
                displayed = screens;
                screen.ItemsSource = screens;
            }
            string? selected = screens.FirstOrDefault(s => s.Device == settings.MonitorDevice)?.Device;
            if (!Equals(screen.SelectedValue, selected)) screen.SelectedValue = selected;
        }
        SyncScreen(_settings);
        _syncControls.Add(SyncScreen);
        screen.SelectionChanged += async (_, _) =>
        {
            if (!_loading && screen.SelectedValue is string device) await Command("screen", value: device);
        };

        var panel = new StackPanel();
        var label = Text("陪伴的屏幕", 14, semi: true);
        label.Margin = new Thickness(0, 0, 0, 9);
        panel.Children.Add(label);
        panel.Children.Add(screen);
        return CardBox(panel, 16);
    }

    private void BuildMood()
    {
        PageTitle("她的小心思", "");
        var grid = new ResponsiveCards(width => width >= 690 ? 3 : width >= 385 ? 2 : 1);
        foreach (var name in new[] { "心情", "精力", "困倦", "好奇", "亲近", "小情绪" })
        {
            var p = new StackPanel();
            var row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Text(name, 13));
            var n = Text("", 12, muted: true);
            Grid.SetColumn(n, 1);
            row.Children.Add(n);
            _numbers[name] = n;
            p.Children.Add(row);

            var bar = new ProgressBar
            {
                Style = (Style)Application.Current.Resources["GlassProgressBarStyle"],
                Minimum = 0,
                Maximum = 1,
                Height = 6
            };
            AutomationProperties.SetName(bar, name);
            _bars[name] = bar;
            p.Children.Add(bar);
            grid.Children.Add(CardBox(p, 16));
        }
        grid.Reflow();
        _page.Children.Add(AddSectionGap(grid));
        _page.Children.Add(AddSectionGap(SectionHeading("最近的小日常")));
        var history = new StackPanel();
        _history = history;
        _page.Children.Add(CardBox(history, 16));
    }

    private void UpdateState()
    {
        string action = _snapshot.Dizzy ? "有点晕" : _snapshot.Action.Chinese(_snapshot.Settings.OutfitId);
        if (_liveAction.Text != action) _liveAction.Text = action;
        if (_liveReason.Text != _snapshot.Reason) _liveReason.Text = _snapshot.Reason;
        if (_pauseButton is { } pause)
        {
            string caption = _snapshot.Paused ? "继续活动" : "暂停活动";
            if (!Equals(pause.Content, caption)) pause.Content = caption;
            pause.IsEnabled = _ready;
        }
        string status = _snapshot.Paused ? "Ⅱ  已暂停" :
            _snapshot.Hidden || _snapshot.FullscreenHidden ? "○  暂时隐藏" : _ready ? "●  正在陪伴" : "正在连接…";
        if (_status.Text != status) _status.Text = status;

        UpdateGalleryState();
        if (_history is not { } history) return;

        var s = _snapshot.State;
        double[] values = [s.Mood, s.Energy, s.Sleepiness, s.Curiosity, s.Affection, s.Annoyance];
        int i = 0;
        foreach (var pair in _bars)
        {
            double value = values[i++];
            if (pair.Value.Value != value) pair.Value.Value = value;
            string number = $"{value:P0}";
            if (_numbers[pair.Key].Text != number) _numbers[pair.Key].Text = number;
        }
        if (!_displayedEvents.SequenceEqual(_snapshot.Events))
        {
            _displayedEvents = _snapshot.Events;
            history.Children.Clear();
            int idx = 0;
            foreach (var item in _snapshot.Events)
            {
                var entry = new StackPanel { Margin = new Thickness(0, idx++ > 0 ? 10 : 0, 0, 0) };
                var t = Text(item.Action.Chinese(item.OutfitId), 12, semi: true);
                t.Margin = new Thickness(0, 0, 0, 2);
                entry.Children.Add(t);
                entry.Children.Add(Text(item.Reason, 11, muted: true));
                history.Children.Add(entry);
            }
        }
    }

    private Border ToggleCard(string title, string note, Func<PetSettings, bool> read, Action<bool> update, GlassToggleSwitch? control = null)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var p = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
        var t = Text(title, 14, semi: true);
        t.Margin = new Thickness(0, 0, 0, 3);
        p.Children.Add(t);
        p.Children.Add(Text(note, 12, muted: true));
        grid.Children.Add(p);

        var toggle = control ?? new GlassToggleSwitch { MinWidth = 44 };
        bool previous = _loading;
        _loading = true;
        toggle.IsOn = read(_settings);
        _loading = previous;
        toggle.VerticalAlignment = VerticalAlignment.Center;
        _syncControls.Add(settings =>
        {
            bool isOn = read(settings);
            if (toggle.IsOn != isOn) toggle.IsOn = isOn;
        });
        AutomationProperties.SetName(toggle, title);
        if (control == null)
        {
            toggle.Toggled += async (_, _) =>
            {
                if (_loading) return;
                update(toggle.IsOn);
                await Save();
            };
        }
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(toggle);
        return CardBox(grid, 14);
    }

    private Border SliderCard(string title, string note, double min, double max,
        Func<PetSettings, double> read, Action<double> update, Func<double, string> format)
    {
        double value = read(_settings);
        var panel = new StackPanel();
        var head = new Grid { Margin = new Thickness(0, 0, 0, 3) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Text(title, 14, semi: true));
        var number = Text(format(value), 13, muted: true);
        Grid.SetColumn(number, 1);
        head.Children.Add(number);
        panel.Children.Add(head);
        panel.Children.Add(Text(note, 12, muted: true));

        var slider = new Slider
        {
            Style = (Style)Application.Current.Resources["GlassSliderStyle"],
            Minimum = min,
            Maximum = max,
            Value = value,
            TickFrequency = .1,
            IsSnapToTickEnabled = true,
            SmallChange = .1,
            LargeChange = .2,
            Margin = new Thickness(0, 8, 0, 0)
        };
        AutomationProperties.SetName(slider, title);
        slider.ValueChanged += (_, _) =>
        {
            double snapped = Math.Round(slider.Value, 1);
            number.Text = format(snapped);
            if (_loading) return;
            update(snapped);
            _sliderSaveTimer.Stop();
            _sliderSaveTimer.Start();
        };
        _syncControls.Add(settings =>
        {
            double target = read(settings);
            if (Math.Abs(slider.Value - target) > 1e-4) slider.Value = target;
        });
        panel.Children.Add(slider);
        return CardBox(panel, 14);
    }

    private T AddSectionGap<T>(T element, double bottom = 14) where T : FrameworkElement
    {
        element.Margin = new Thickness(element.Margin.Left, element.Margin.Top, element.Margin.Right, bottom);
        return element;
    }

    private TextBlock SectionHeading(string title)
    {
        var heading = Text(title, 16, semi: true);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        return heading;
    }

    private Border CardBox(UIElement child, double padding = 20) => new()
    {
        Child = child,
        Padding = new Thickness(padding),
        CornerRadius = new CornerRadius(10),
        Background = Card,
        BorderBrush = Stroke,
        BorderThickness = new Thickness(1)
    };

    private TextBlock Text(string value, double size, bool muted = false, bool semi = false) => new()
    {
        Text = value,
        FontSize = size,
        Foreground = muted ? Muted : Ink,
        FontWeight = semi ? FontWeights.Medium : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        LineHeight = size * 1.5
    };

    private Button Btn(string label, Func<Task> action, bool accent = false)
    {
        var b = new Button
        {
            Content = label,
            Style = (Style)Application.Current.Resources[accent ? "GlassAccentButtonStyle" : "GlassButtonStyle"]
        };
        b.Click += async (_, _) => await action();
        return b;
    }

    private Button BuildRestoreButton()
    {
        const string label = "找回心爱";
        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Card, BorderBrush = Stroke, BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 9, 0),
            Child = new TextBlock
            {
                Text = "\uE80F",
                FontFamily = (FontFamily)Application.Current.Resources["GlassIconFont"],
                FontSize = 13,
                Foreground = Ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        var caption = Text(label, 14, semi: true);
        caption.VerticalAlignment = VerticalAlignment.Center;
        caption.TextWrapping = TextWrapping.NoWrap;
        Grid.SetColumn(caption, 1);
        content.Children.Add(caption);

        var button = new Button
        {
            Style = (Style)Application.Current.Resources["SidebarRestoreButtonStyle"],
            Tag = new CornerRadius(12),
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = Card,
            BorderBrush = Stroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            ToolTip = "回到屏幕底部并恢复活动"
        };
        AutomationProperties.SetName(button, label);
        button.Click += async (_, _) => await Command("home");
        return button;
    }
}
