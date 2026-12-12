using System.Windows;
using System.Windows.Controls.Primitives;

namespace Cocoa.Settings;

/// <summary>
/// Semantic toggle pill styled with Glassmorphism optics and WinUI-like IsOn/Toggled ergonomics.
/// </summary>
internal sealed class GlassToggleSwitch : ToggleButton
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
        nameof(IsOn), typeof(bool), typeof(GlassToggleSwitch),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsOnPropertyChanged));

    public event RoutedEventHandler? Toggled;

    private bool _syncing;

    static GlassToggleSwitch()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(GlassToggleSwitch),
            new FrameworkPropertyMetadata(typeof(GlassToggleSwitch)));
    }

    public bool IsOn
    {
        get => (bool)GetValue(IsOnProperty);
        set => SetValue(IsOnProperty, value);
    }

    protected override void OnChecked(RoutedEventArgs e)
    {
        base.OnChecked(e);
        SyncFromChecked(true);
    }

    protected override void OnUnchecked(RoutedEventArgs e)
    {
        base.OnUnchecked(e);
        SyncFromChecked(false);
    }

    private void SyncFromChecked(bool value)
    {
        if (!_syncing)
        {
            _syncing = true;
            try
            {
                if (IsOn != value) SetCurrentValue(IsOnProperty, value);
            }
            finally { _syncing = false; }
        }
        Toggled?.Invoke(this, new RoutedEventArgs());
    }

    private static void OnIsOnPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var toggle = (GlassToggleSwitch)d;
        if (toggle._syncing) return;
        toggle._syncing = true;
        try
        {
            bool target = (bool)e.NewValue;
            if (toggle.IsChecked != target) toggle.SetCurrentValue(IsCheckedProperty, target);
        }
        finally { toggle._syncing = false; }
    }
}
