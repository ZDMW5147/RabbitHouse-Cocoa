using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Cocoa.Core;

namespace Cocoa.Settings;

/// <summary>
/// ComboBox with an independent DWM-blurred Glassmorphism dropdown window that matches the host material.
/// </summary>
internal sealed class GlassComboBox : ComboBox
{
    public static readonly DependencyProperty PlaceholderTextProperty = DependencyProperty.Register(
        nameof(PlaceholderText), typeof(string), typeof(GlassComboBox), new PropertyMetadata(""));

    private GlassDropdownWindow? _dropdown;
    private BackdropPreference _preset = BackdropPreference.MicaAlt;
    private bool _dark;
    private Color _tint = Color.FromArgb(186, 244, 246, 252);

    static GlassComboBox()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(GlassComboBox),
            new FrameworkPropertyMetadata(typeof(GlassComboBox)));
    }

    public string PlaceholderText
    {
        get => (string)GetValue(PlaceholderTextProperty);
        set => SetValue(PlaceholderTextProperty, value);
    }

    internal GlassDropdownWindow? MaterialPopup => _dropdown;
    internal bool HasTintedSurface => _dropdown?.HasTintedSurface == true;

    internal void UseMaterial(BackdropPreference preset, bool dark, Color tint)
    {
        _preset = preset;
        _dark = dark;
        _tint = tint;
        _dropdown?.ApplyMaterial(preset, dark, tint);
    }

    internal bool IsMaterialDropdownOpen => _dropdown?.IsOpen == true;

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!IsEnabled || Items.Count == 0) return;
        Focus();
        ToggleDropdown();
        e.Handled = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.F4 || (Keyboard.Modifiers & ModifierKeys.Alt) != 0 && key is Key.Up or Key.Down)
        {
            ToggleDropdown();
            e.Handled = true;
            return;
        }

        if (_dropdown is { IsOpen: true } dropdown)
        {
            if (key == Key.Tab)
                SetDropDownClosed();
            else if (dropdown.HandleKey(key))
            {
                e.Handled = true;
                return;
            }
        }
        else if (key is Key.Down or Key.Up or Key.Space or Key.Enter)
        {
            SetDropDownOpen();
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new MaterialComboPeer(this);

    private void ToggleDropdown()
    {
        if (IsMaterialDropdownOpen) SetDropDownClosed();
        else SetDropDownOpen();
    }

    internal void SetDropDownOpen()
    {
        if (!IsEnabled || !IsVisible || Items.Count == 0 || IsMaterialDropdownOpen)
            return;
        OpenDropdownWindow();
        NotifyExpansion(ExpandCollapseState.Collapsed, ExpandCollapseState.Expanded);
    }

    private void OpenDropdownWindow()
    {
        if (_dropdown is null)
        {
            _dropdown = new GlassDropdownWindow(this);
            _dropdown.Closed += (_, _) => _dropdown = null;
        }

        _dropdown.ApplyMaterial(_preset, _dark, _tint);
        _dropdown.ShowForAnchor(this);
    }

    internal void CommitIndex(int index)
    {
        SetDropDownClosed();
        if (index >= 0 && index < Items.Count)
            SetCurrentValue(SelectedIndexProperty, index);
    }

    internal void SetDropDownClosed()
    {
        if (!IsMaterialDropdownOpen) return;
        _dropdown?.HideDropdown();
        NotifyExpansion(ExpandCollapseState.Expanded, ExpandCollapseState.Collapsed);
    }

    internal void DisposeDropdown()
    {
        SetDropDownClosed();
        _dropdown?.ForceClose();
    }

    private void NotifyExpansion(ExpandCollapseState before, ExpandCollapseState after)
    {
        if (UIElementAutomationPeer.FromElement(this) is MaterialComboPeer peer)
            peer.RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty, before, after);
    }

    private sealed class MaterialComboPeer(GlassComboBox owner) : ComboBoxAutomationPeer(owner), IExpandCollapseProvider
    {
        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.ExpandCollapse ? this : base.GetPattern(patternInterface);

        ExpandCollapseState IExpandCollapseProvider.ExpandCollapseState =>
            owner.IsMaterialDropdownOpen ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;

        void IExpandCollapseProvider.Expand()
        {
            if (!owner.IsEnabled) throw new ElementNotEnabledException();
            owner.SetDropDownOpen();
        }

        void IExpandCollapseProvider.Collapse() => owner.SetDropDownClosed();
    }
}

/// <summary>
/// Independent non-activating top-level glass popup window with its own DWM backdrop instance and tinted overlay.
/// </summary>
internal sealed class GlassDropdownWindow : Window
{
    private readonly GlassComboBox _ownerCombo;
    private readonly Border _surface = new()
    {
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(5),
        BorderThickness = new Thickness(1)
    };
    private readonly ListBox _list = new()
    {
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };
    private readonly SolidColorBrush _surfaceBrush = new();
    private BackdropPreference _preset = BackdropPreference.MicaAlt;
    private bool _dark;
    private Color _tint;
    private Window? _attachedOwner;
    private bool _allowClose;
    private bool _syncingSelection;
    private bool _nativeOutline;

    internal bool IsOpen => IsVisible;
    internal int NativeMaterial { get; private set; }
    internal string ControllerName { get; private set; } = "None";
    internal BackdropPreference AppliedPreset => _preset;
    internal IntPtr Handle { get; private set; }
    internal bool HasTintedSurface => ReferenceEquals(_surface.Background, _surfaceBrush) &&
                                      (SystemParameters.HighContrast || _surfaceBrush.Color.A > 0);
    internal bool IsConstrainedToRootBounds => false;
    internal bool HasUniformOutline => _surface.BorderThickness == new Thickness(1) &&
        (_nativeOutline
            ? _surface.CornerRadius == new CornerRadius(0) && ReferenceEquals(_surface.BorderBrush, Brushes.Transparent)
            : _surface.CornerRadius == new CornerRadius(12) && _surface.BorderBrush is SolidColorBrush);

    internal GlassDropdownWindow(GlassComboBox ownerCombo)
    {
        _ownerCombo = ownerCombo;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Topmost = true;
        FontFamily = ownerCombo.FontFamily;
        FontSize = 13;

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            GlassFrameThickness = WindowChrome.GlassFrameCompleteThickness,
            ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });
        WindowChrome.SetIsHitTestVisibleInChrome(_surface, true);

        _list.SetResourceReference(StyleProperty, "GlassDropdownListStyle");
        _list.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "GlassDropdownItemStyle");
        _surface.SetResourceReference(Border.BorderBrushProperty, "GlassStrokeBrush");
        _surface.Child = _list;
        Content = _surface;

        _list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (_syncingSelection) return;
            if (ItemsControl.ContainerFromElement(_list, e.OriginalSource as DependencyObject) is ListBoxItem item)
            {
                int index = _list.ItemContainerGenerator.IndexFromContainer(item);
                if (index >= 0) _ownerCombo.CommitIndex(index);
            }
        };
        SourceInitialized += (_, _) =>
        {
            // The popup accepts clicks and leaves keyboard focus on its owning combo box.
            var hwnd = new WindowInteropHelper(this).Handle;
            BackdropHost.KeepPopupNonActivating(hwnd);
            HwndSource.FromHwnd(hwnd)?.AddHook(KeepOwnerActive);
        };
        Closing += (_, e) =>
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                _ownerCombo.SetDropDownClosed();
            }
            else
            {
                DetachOwnerHandlers();
            }
        };
        Closed += (_, _) => DetachOwnerHandlers();
    }

    private static IntPtr KeepOwnerActive(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int MouseActivate = 0x0021;
        if (message != MouseActivate) return IntPtr.Zero;

        const int NoActivate = 3;
        handled = true;
        return new IntPtr(NoActivate);
    }

    internal bool HandleKey(Key key)
    {
        if (key is Key.Enter or Key.Space)
        {
            if (_list.SelectedIndex >= 0) _ownerCombo.CommitIndex(_list.SelectedIndex);
            return true;
        }
        if (key == Key.Escape)
        {
            _ownerCombo.SetDropDownClosed();
            return true;
        }

        int last = _list.Items.Count - 1;
        int index = key switch
        {
            Key.Up => _list.SelectedIndex < 0 ? last : Math.Max(0, _list.SelectedIndex - 1),
            Key.Down => Math.Min(last, _list.SelectedIndex + 1),
            Key.Home => 0,
            Key.End => last,
            _ => -1
        };
        if (index < 0) return false;

        _list.SelectedIndex = index;
        _list.ScrollIntoView(_list.SelectedItem);
        return true;
    }

    internal void ApplyMaterial(BackdropPreference preset, bool dark, Color tint)
    {
        _preset = preset;
        _dark = dark;
        _tint = tint;
        _surfaceBrush.Color = SystemParameters.HighContrast ? SystemColors.WindowColor : tint;
        _surface.Background = _surfaceBrush;

        if (_attachedOwner is not null)
            SyncOwnerResources(_attachedOwner);

        if (Handle != IntPtr.Zero) RefreshBackdrop();
    }

    private void RefreshBackdrop()
    {
        var result = BackdropHost.ApplyBackdrop(Handle, _preset, _dark);
        NativeMaterial = result.NativeMaterial;
        ControllerName = result.ControllerName;

        Color outline = SystemParameters.HighContrast ? SystemColors.WindowTextColor :
            _dark ? Color.FromRgb(63, 63, 72) : Color.FromRgb(210, 209, 214);
        _nativeOutline = BackdropHost.TrySetPopupOutline(Handle, outline);

        // The DWM already clips and outlines the HWND at the monitor scale.
        _surface.CornerRadius = new CornerRadius(_nativeOutline ? 0 : 12);
        if (_nativeOutline)
            _surface.BorderBrush = Brushes.Transparent;
        else
            _surface.SetResourceReference(Border.BorderBrushProperty, "GlassStrokeBrush");
    }

    internal void ShowForAnchor(GlassComboBox anchor)
    {
        var ownerWindow = Window.GetWindow(anchor);
        if (ownerWindow is not null)
        {
            AttachOwnerHandlers(ownerWindow);
            SyncOwnerResources(ownerWindow);
        }

        _syncingSelection = true;
        try
        {
            _list.Items.Clear();
            string? path = anchor.DisplayMemberPath;
            foreach (var item in anchor.Items)
            {
                string text = string.IsNullOrEmpty(path)
                    ? item?.ToString() ?? ""
                    : item?.GetType().GetProperty(path)?.GetValue(item)?.ToString() ?? item?.ToString() ?? "";
                _list.Items.Add(text);
            }
            _list.SelectedIndex = anchor.SelectedIndex;
        }
        finally
        {
            _syncingSelection = false;
        }

        if (Handle == IntPtr.Zero)
            Handle = new WindowInteropHelper(this).EnsureHandle();

        RefreshBackdrop();

        var source = PresentationSource.FromVisual(anchor);
        double scale = source?.CompositionTarget?.TransformToDevice.M11 ?? BackdropHost.DpiScale(Handle);
        double anchorWidthDip = Math.Max(anchor.ActualWidth, 120);
        _surface.Measure(new Size(anchorWidthDip, 320));
        double desiredHeightDip = Math.Min(Math.Max(_surface.DesiredSize.Height, 44), 300);

        Point screenOriginPx = anchor.PointToScreen(new Point(0, 0));
        int widthPx = (int)Math.Ceiling(anchorWidthDip * scale);
        int heightPx = (int)Math.Ceiling(desiredHeightDip * scale);
        int anchorHeightPx = (int)Math.Ceiling(anchor.ActualHeight * scale);
        var workArea = BackdropHost.GetWorkArea(Handle);

        int xPx = Math.Clamp((int)Math.Round(screenOriginPx.X), workArea.Left, Math.Max(workArea.Left, workArea.Right - widthPx));
        int belowY = (int)Math.Round(screenOriginPx.Y) + anchorHeightPx + (int)Math.Round(4 * scale);
        int aboveY = (int)Math.Round(screenOriginPx.Y) - heightPx - (int)Math.Round(4 * scale);
        int yPx = belowY + heightPx <= workArea.Bottom ? belowY : Math.Max(workArea.Top, aboveY);

        Width = anchorWidthDip;
        Height = desiredHeightDip;
        BackdropHost.MoveAndResize(Handle, xPx, yPx, widthPx, heightPx);
        Show();
        BackdropHost.MoveAndResize(Handle, xPx, yPx, widthPx, heightPx);
        RefreshBackdrop();

        if (_list.SelectedIndex >= 0)
            _list.ScrollIntoView(_list.SelectedItem);
    }

    private void SyncOwnerResources(Window ownerWindow)
    {
        foreach (var key in ownerWindow.Resources.Keys)
            Resources[key] = ownerWindow.Resources[key];
    }

    private void AttachOwnerHandlers(Window ownerWindow)
    {
        if (ReferenceEquals(_attachedOwner, ownerWindow)) return;
        DetachOwnerHandlers();
        _attachedOwner = ownerWindow;
        if (Owner != ownerWindow) Owner = ownerWindow;
        ownerWindow.LocationChanged += OnOwnerMovedOrResized;
        ownerWindow.SizeChanged += OnOwnerMovedOrResized;
        ownerWindow.Deactivated += OnOwnerDeactivated;
        ownerWindow.PreviewMouseDown += OnOwnerPreviewMouseDown;
    }

    private void DetachOwnerHandlers()
    {
        if (_attachedOwner is null) return;
        _attachedOwner.LocationChanged -= OnOwnerMovedOrResized;
        _attachedOwner.SizeChanged -= OnOwnerMovedOrResized;
        _attachedOwner.Deactivated -= OnOwnerDeactivated;
        _attachedOwner.PreviewMouseDown -= OnOwnerPreviewMouseDown;
        _attachedOwner = null;
    }

    private void OnOwnerMovedOrResized(object? sender, EventArgs e)
    {
        if (IsVisible) _ownerCombo.SetDropDownClosed();
    }

    private void OnOwnerDeactivated(object? sender, EventArgs e)
    {
        if (!IsVisible) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible && !IsActive)
                _ownerCombo.SetDropDownClosed();
        });
    }

    private void OnOwnerPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsVisible && !_ownerCombo.IsMouseOver)
            _ownerCombo.SetDropDownClosed();
    }

    internal void HideDropdown()
    {
        if (IsVisible) Hide();
    }

    internal void ForceClose()
    {
        _allowClose = true;
        DetachOwnerHandlers();
        Close();
    }
}
