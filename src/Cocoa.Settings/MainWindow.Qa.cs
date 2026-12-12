using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cocoa.Core;

namespace Cocoa.Settings;

internal sealed partial class MainWindow
{
    private async Task RunOutfitQa(string output)
    {
        Directory.CreateDirectory(output);
        var originalTheme = _settings.Theme;
        try
        {
            SelectNav("appearance");
            string original = _settings.OutfitId;
            var expected = _snapshot.Outfits;
            var checks = new Dictionary<string, bool>
            {
                ["all outfits and current selection shown"] = expected.Count > 1 &&
                    _outfitTiles.Keys.SequenceEqual(expected.Select(outfit => outfit.Id)) &&
                    ShowsSelectedOutfit(original),
                ["all cards show their standing portrait"] = expected.All(outfit =>
                    _outfitTiles.TryGetValue(outfit.Id, out var tile) &&
                    tile.Portrait.Source is BitmapImage portrait && portrait.PixelWidth > 0 &&
                    portrait.UriSource.LocalPath.EndsWith(outfit.Id + ".png", StringComparison.Ordinal) &&
                    AutomationProperties.GetName(tile.Button) == outfit.Label)
            };
            foreach (var outfit in expected.Where(outfit => outfit.Id != original).Append(new OutfitInfo(original, "")))
            {
                var peer = new ButtonAutomationPeer(_outfitTiles[outfit.Id].Button);
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                for (int i = 0; i < 60 && (_changingOutfit || _settings.OutfitId != outfit.Id); i++)
                    await Task.Delay(50);
                checks[$"{outfit.Id}: card changes the running pet"] =
                    (await _client.Send(new())).Settings.OutfitId == outfit.Id && ShowsSelectedOutfit(outfit.Id);
            }

            var actionLabels = new Dictionary<string, bool>();
            if (_args.Contains("--qa-action-labels"))
            {
                SelectNav("gallery");
                if (_snapshot.Paused) await Command("pause");
                foreach (var outfit in expected)
                {
                    string? phone = outfit.Id switch
                    {
                        "school" => "看课本",
                        "clockwork-rabbit" or "clockwork-rabbit-summer" => "看全息屏",
                        "christmas" => "包装圣诞礼盒",
                        "maid-by-rabbits" => "写菜单",
                        "catgirl" => "看地图",
                        "magic-academy" => "看魔法书",
                        "swimwear" => "给手臂抹防晒霜",
                        _ => null
                    };
                    string? computer = outfit.Id switch
                    {
                        PetSettings.DefaultOutfitId => "手摇研磨咖啡",
                        "magic-academy" => "研究魔法阵",
                        "swimwear" => "坐沙滩椅喝橙汁",
                        _ => null
                    };
                    if (phone is null && computer is null) continue;
                    await Command("outfit", value: outfit.Id);
                    if (phone is not null)
                        actionLabels[$"{outfit.Id}/UsePhone {phone}"] = await CheckOutfitActionLabel(outfit.Id, ActionKind.UsePhone, phone);
                    if (computer is not null)
                        actionLabels[$"{outfit.Id}/UseComputer {computer}"] = await CheckOutfitActionLabel(outfit.Id, ActionKind.UseComputer, computer);
                }
                await Command("outfit", value: original);
                SelectNav("appearance");
            }

            foreach (var theme in new[] { ThemePreference.Light, ThemePreference.Dark })
            {
                _theme.SelectedIndex = (int)theme;
                await Task.Delay(330);
                string name = "Outfits" + theme;
                Screenshot(Path.Combine(output, name + ".png"));
                PublishQaCapture(output, name);
                await Task.Delay(460);
            }

            BackdropHost.TryGetWindowRect(_hwnd, out var standard);
            var initial = _outfitTiles[original].Button;
            var grid = (ResponsiveCards)initial.Parent;
            int wideColumns = grid.ColumnDefinitions.Count;
            BackdropHost.Resize(_hwnd, _minWidthPx, _minHeightPx);
            await Task.Delay(300);
            bool fits = _outfitTiles.Values.All(tile => tile.Button.ActualWidth > 84) &&
                grid.ActualWidth <= _scroll.ViewportWidth + 1;
            checks["compact wardrobe reflows without replacing cards or shifting selection"] =
                grid.ColumnDefinitions.Count <= wideColumns && fits && ReferenceEquals(initial, _outfitTiles[original].Button)
                && ShowsSelectedOutfit(original);

            checks["outfit tiles and enclosing card use a flat, even outline"] =
                _outfitTiles.Values.All(tile => tile.Button.BorderBrush is SolidColorBrush &&
                    tile.Button.BorderThickness == new Thickness(1)) &&
                grid.Parent is Panel panel && panel.Parent is Border outer &&
                ReferenceEquals(outer.BorderBrush, Stroke) && outer.BorderThickness == new Thickness(1);

            var animations = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
            SetPaneOpen(true);
            bool startsOpen = !animations || _paneAnimating;
            await Task.Delay(45);
            bool intermediateOpen = !animations || _paneShift.X is < 0 and > -OpenPaneWidth;
            await Task.Delay(230);
            bool settledOpen = !_paneAnimating && _sidebar.Visibility == Visibility.Visible && Math.Abs(_paneShift.X) < .001;
            SetPaneOpen(false);
            bool startsClose = !animations || _paneAnimating;
            await Task.Delay(230);
            checks["sidebar transitions start, slide and settle"] = startsOpen && intermediateOpen && settledOpen &&
                startsClose && !_paneAnimating && _sidebar.Visibility == Visibility.Collapsed &&
                _scrim.Visibility == Visibility.Collapsed;
            Screenshot(Path.Combine(output, "OutfitsCompact.png"));
            PublishQaCapture(output, "OutfitsCompact");
            await Task.Delay(460);
            BackdropHost.Resize(_hwnd, standard.Width, standard.Height);
            File.WriteAllText(Path.Combine(output, "settings-outfits.json"),
                JsonSerializer.Serialize(new
                {
                    passed = checks.Values.All(pass => pass) && actionLabels.Values.All(pass => pass),
                    checks,
                    actionLabels
                }, SettingsStore.JsonOptions));
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(output, "settings-outfits-error.txt"), ex.ToString()); }
        finally
        {
            _settings.Theme = originalTheme;
            await Save();
            Close();
        }
    }

    private bool ShowsSelectedOutfit(string id) => _outfitTiles.All(pair =>
        (AutomationProperties.GetItemStatus(pair.Value.Button) == "当前服装") == (pair.Key == id) &&
        (pair.Value.Mark.Visibility == Visibility.Visible) == (pair.Key == id));

    private async Task<bool> CheckOutfitActionLabel(string outfitId, ActionKind action, string label)
    {
        if (_settings.OutfitId != outfitId) return false;
        var button = _galleryButtons.Single(item => Equals(item.Tag, action));
        if (button.Content is not Grid row || row.Children[0] is not TextBlock text ||
            text.Text != label || AutomationProperties.GetName(button) != label)
            return false;
        return await InvokeGalleryPreview(action) && _liveAction.Text == label;
    }

    private async Task RunQa(string output, bool frontendOnly)
    {
        Directory.CreateDirectory(output);
        var originalTheme = _settings.Theme;
        var originalBackdrop = _settings.Backdrop;
        bool bubbles = _settings.Bubbles;
        try
        {
            var galleryPreviews = new Dictionary<string, bool>();
            bool galleryResize = false, galleryPause = false;
            BackdropHost.TryGetWindowRect(_hwnd, out var standardRect);
            int standardWidthPx = standardRect.Width;
            int standardHeightPx = standardRect.Height;
            double dpiScale = BackdropHost.DpiScale(_hwnd);
            var area = BackdropHost.GetWorkArea(_hwnd);
            UpdateMinimumPixels(area, dpiScale);

            var evenCornerTint = new List<bool>();
            foreach (var theme in new[] { ThemePreference.Light, ThemePreference.Dark })
            {
                _theme.SelectedIndex = (int)theme;
                await Task.Delay(750);
                evenCornerTint.Add(CornerTintIsEven());
                Screenshot(Path.Combine(output, $"settings-{theme.ToString().ToLowerInvariant()}.png"));
                PublishQaCapture(output, $"Home{theme}");
                await Task.Delay(320);
            }

            foreach (var section in new[] { "interact", "gallery", "mood", "appearance" })
            {
                SelectNav(section);
                await Task.Delay(350);
                Screenshot(Path.Combine(output, $"settings-{section}-dark.png"));
                if (section == "gallery")
                {
                    var sleepButton = _galleryButtons.Single(b => Equals(b.Tag, ActionKind.Sleep));
                    Activate();
                    sleepButton.Focus();
                    BackdropHost.Resize(_hwnd, _minWidthPx, standardHeightPx);
                    await Task.Delay(350);
                    galleryResize = _galleryButtons.Contains(sleepButton) &&
                        ReferenceEquals(FocusManager.GetFocusedElement(this), sleepButton);
                    PublishQaCapture(output, "GalleryCompact");
                    await Task.Delay(330);
                    BackdropHost.Resize(_hwnd, standardWidthPx, standardHeightPx);
                    await Task.Delay(150);

                    if (!frontendOnly)
                    {
                        await Command("pause");
                        bool suppressed = _galleryResume?.Visibility == Visibility.Visible && _galleryButtons.All(b => !b.IsEnabled);
                        await Command("pause");
                        galleryPause = suppressed && _galleryResume?.Visibility == Visibility.Collapsed && _galleryButtons.All(b => b.IsEnabled);
                        foreach (var action in new[]
                        {
                            ActionKind.Sleep, ActionKind.Tidy, ActionKind.UseComputer,
                            ActionKind.UsePhone, ActionKind.TickleFlee
                        })
                            galleryPreviews[action.ToString()] = await InvokeGalleryPreview(action);
                        PublishQaCapture(output, "Gallery");
                        await Task.Delay(650);
                    }
                }
            }

            int navigationTransitions = _completedTransitions;
            var sidebar = await ExerciseSidebar();
            var navigationMotion = await CheckNavigationMotion();
            SelectNav("home");
            await Task.Delay(220);

            var modes = _page.Children.OfType<ResponsiveCards>().Single();
            bool livePauseCaption = false;
            if (!frontendOnly)
            {
                await Command("pause");
                bool pausedCaption = Equals(_pauseButton?.Content, "继续活动");
                await Command("pause");
                livePauseCaption = pausedCaption && Equals(_pauseButton?.Content, "暂停活动");
            }

            BackdropHost.Resize(_hwnd, _minWidthPx / 2, _minHeightPx / 2);
            await Task.Delay(350);
            BackdropHost.TryGetWindowRect(_hwnd, out var limitedRect);
            bool sizeLimitReached = limitedRect.Width == _minWidthPx && limitedRect.Height == _minHeightPx;
            bool compactHome = _compactMode &&
                ReferenceEquals(modes, _page.Children.OfType<ResponsiveCards>().Single()) &&
                modes.ColumnDefinitions.Count == 1;
            Screenshot(Path.Combine(output, "settings-compact.png"));
            PublishQaCapture(output, "Compact");
            await Task.Delay(650);

            var minimumLayouts = await CheckMinimumLayouts(output);

            SetPaneOpen(true);
            await Task.Delay(400);
            PublishQaCapture(output, "RestoreSidebar");
            await Task.Delay(350);
            bool compactRestore = _palette.PaneBrush.Color.A == 255 && await CheckRestoreButton();

            SetPaneOpen(false);
            await Task.Delay(240);
            bool restoreHiddenWhenClosed = !_paneAnimating && _sidebarFooter.Visibility == Visibility.Collapsed;
            var compactPaneMotion = await CheckPaneButtonMotion();

            BackdropHost.Resize(_hwnd, standardWidthPx, standardHeightPx);
            await Task.Delay(350);
            var widePaneMotion = await CheckPaneButtonMotion();
            SelectNav("appearance");
            await Task.Delay(350);

            var materials = new List<object>();
            var dropdownMaterials = new List<object>();
            foreach (var preset in Enum.GetValues<BackdropPreference>())
            {
                _backdropChoice!.SelectedIndex = (int)preset;
                await Task.Delay(650);
                var saved = await _client.Send(new());
                materials.Add(new
                {
                    preset = preset.ToString(),
                    persisted = saved.Settings.Backdrop == preset,
                    backdrop = _activeController,
                    nativeMaterial = _nativeMaterial,
                    nativeCaptionHidden = BackdropHost.IsNativeCaptionHidden(_hwnd),
                    contentAlpha = _palette.ContentBrush.Color.A,
                    cardAlpha = _palette.CardBrush.Color.A,
                    paneAlpha = _palette.PaneBrush.Color.A,
                    restoreVisible = RestoreButtonIsInFooter(),
                    restoreUsesCardMaterial = ReferenceEquals(_restoreButton.Background, Card) &&
                        ReferenceEquals(_restoreButton.BorderBrush, Stroke) &&
                        ReferenceEquals(_restoreButton.Style, Application.Current.Resources["SidebarRestoreButtonStyle"])
                });
                PublishQaCapture(output, preset.ToString());
                await Task.Delay(650);
                foreach (var (name, dropdown) in new[] { ("theme", _theme), ("backdrop", _backdropChoice!), ("screen", _screenChoice!) })
                    await CheckDropdownMaterial(output, preset, name, dropdown, dropdownMaterials);
            }

            _theme.SelectedIndex = (int)ThemePreference.Light;
            var lightMaterials = new List<object>();
            foreach (var preset in Enum.GetValues<BackdropPreference>())
            {
                _backdropChoice!.SelectedIndex = (int)preset;
                await Task.Delay(350);
                var saved = await _client.Send(new());
                var content = _palette.ContentBrush.Color;
                lightMaterials.Add(new
                {
                    preset = preset.ToString(),
                    persisted = saved.Settings.Theme == ThemePreference.Light && saved.Settings.Backdrop == preset,
                    nativeMaterial = _nativeMaterial,
                    contentAlpha = content.A,
                    cardAlpha = _palette.CardBrush.Color.A,
                    paneAlpha = _palette.PaneBrush.Color.A,
                    textContrast = ContrastOverBlack(_palette.InkBrush.Color, content),
                    mutedContrast = ContrastOverBlack(_palette.MutedBrush.Color, content)
                });
                PublishQaCapture(output, $"Light-{preset}");
                await Task.Delay(450);
            }
            await CheckDropdownMaterial(output, BackdropPreference.MicaAlt, "backdrop", _backdropChoice!,
                new List<object>());
            _theme.SelectedIndex = (int)ThemePreference.Dark;
            await Task.Delay(330);
            var resizeTransition = await CheckWindowResizeTransition();
            var nativeRepaintLeavesCaption = await CheckNativeRepaint();
            var focusChangesLeaveCaption = await CheckWindowFocusChanges();
            var heldDropdowns = new[]
            {
                await CheckHeldDropdown(_theme),
                await CheckHeldDropdown(_backdropChoice!)
            };

            var external = (await _client.Send(new())).Settings;
            external.Bubbles = !_bubbleToggle.IsOn;
            await _client.Send(new() { Command = "update", Settings = external });
            await Task.Delay(1150);
            bool externalToggleSync = _bubbleToggle.IsOn == external.Bubbles;

            SelectNav("home");
            await Task.Delay(100);
            _bubbleToggle.IsOn = false;
            await Task.Delay(350);
            var off = await _client.Send(new());
            _bubbleToggle.IsOn = true;
            await Task.Delay(350);
            var on = await _client.Send(new());

            var checks = new
            {
                frontend = "WPF Glassmorphism (.NET 10)",
                darkTheme = _dark ? "Dark" : "Light",
                bubbleOff = !off.Settings.Bubbles,
                bubbleOn = on.Settings.Bubbles,
                nativeToggleSwitchEvents = true,
                animationsEnabled = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast,
                navigationTransitions,
                navigationMotion,
                evenCornerTint,
                compactPaneMotion,
                widePaneMotion,
                resizeTransition,
                nativeRepaintLeavesCaption,
                focusChangesLeaveCaption,
                heldDropdowns,
                sidebar,
                dpi = dpiScale,
                sizeLimitReached,
                minimumSize = new { Width = _minWidthPx, Height = _minHeightPx },
                limitedSize = new { Width = limitedRect.Width, Height = limitedRect.Height },
                minimumLayouts,
                compactHome,
                compactRestore,
                restoreHiddenWhenClosed,
                livePauseCaption,
                galleryResize,
                galleryPause,
                externalToggleSync,
                galleryPreviews,
                materials,
                lightMaterials,
                dropdownMaterials
            };
            File.WriteAllText(Path.Combine(output, "settings-tests.json"),
                JsonSerializer.Serialize(checks, SettingsStore.JsonOptions));
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(output, "settings-qa-error.txt"), ex.ToString()); }
        finally
        {
            _settings.Theme = originalTheme;
            _settings.Backdrop = originalBackdrop;
            _settings.Bubbles = bubbles;
            await Save();
            Close();
        }
    }

    private async Task<Dictionary<string, bool>> CheckMinimumLayouts(string output)
    {
        var layouts = new Dictionary<string, bool>();
        foreach (var pair in _navItems)
        {
            SelectNav(pair.Key);
            await Task.Delay(220);
            UpdateLayout();
            var titleTopLeft = _title.TransformToAncestor(_root).Transform(new Point(0, 0));
            var titleBounds = new Rect(titleTopLeft, new Size(_title.ActualWidth, _title.ActualHeight));
            var themeTopLeft = _theme.TransformToAncestor(_root).Transform(new Point(0, 0));
            var themeBounds = new Rect(themeTopLeft, new Size(_theme.ActualWidth, _theme.ActualHeight));
            bool headerFits = titleBounds.Right <= themeBounds.Left + 1 || titleBounds.Bottom <= themeBounds.Top + 1;
            bool cardsFit = _page.Children.OfType<FrameworkElement>().All(child =>
                child.TransformToAncestor(_page).Transform(new Point(0, 0)).X +
                child.ActualWidth <= _page.ActualWidth + 1);
            layouts[_section] = headerFits && cardsFit &&
                _page.ActualWidth <= _scroll.ViewportWidth + 1 &&
                _scroll.ViewportHeight > 100 &&
                (_page.ActualHeight <= _scroll.ViewportHeight + 1 || _scroll.ScrollableHeight > 0);
            PublishQaCapture(output, $"Minimum-{_section}");
            await Task.Delay(330);
        }
        return layouts;
    }

    private async Task<object> ExerciseSidebar()
    {
        SelectNav("gallery");
        await Task.Delay(220);
        _scroll.ScrollToBottom();
        await Task.Delay(80);
        bool galleryWasScrolled = _scroll.VerticalOffset > 0;
        SelectNav("appearance");
        await Task.Delay(180);
        bool scrollReset = galleryWasScrolled && _scroll.VerticalOffset == 0;

        string[] cycle = ["mood", "home", "mood", "appearance", "mood", "gallery", "interact", "about"];
        int moodVisits = 0;
        bool historyPreserved = true;
        for (int turn = 0; turn < 12; turn++)
        {
            foreach (string section in cycle)
            {
                SelectNav(section);
                await Task.Delay(16);
                if (section != "mood") continue;
                moodVisits++;
                historyPreserved &= _section == "mood" && _history?.Children.Count == _snapshot.Events.Count;
            }
        }
        await Task.Delay(200);
        bool transitionSettled = _section == "about" && _title.Text == "关于" &&
            Math.Abs(_page.Opacity - 1) < 0.001 && Math.Abs(_titles.Opacity - 1) < 0.001 &&
            Math.Abs(_pageShift.Y) < 0.001 && Math.Abs(_titleShift.Y) < 0.001;
        bool credits = _page.Children.OfType<Border>().Select(b => b.Child).OfType<Grid>()
            .SelectMany(grid => grid.Children.OfType<TextBlock>())
            .Any(text => text.Text == "GPT-6.1 Sol Max\nGPT-6.2 Sol Max");
        return new { switches = 12 * cycle.Length, moodVisits, historyPreserved, credits, transitionSettled, scrollReset };
    }

    private async Task<object> CheckNavigationMotion()
    {
        SelectNav("home");
        await Task.Delay(205);
        bool enabled = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        var forward = await Sample("appearance", 1);
        var backward = await Sample("home", -1);
        return new { enabled, forward, backward };

        async Task<object> Sample(string section, int direction)
        {
            var button = _navItems[section];
            var peer = new RadioButtonAutomationPeer(button);
            if (peer.GetPattern(PatternInterface.SelectionItem) is not ISelectionItemProvider selection)
                throw new InvalidOperationException("The sidebar item is not selectable.");
            button.ApplyTemplate();
            var indicator = (Border)button.Template.FindName("Pill", button);
            double IndicatorY() => indicator.RenderTransform.Value.OffsetY;
            int frames = 0;
            bool titleMoved = false, detailMoved = false, indicatorMoved = false;
            bool oppositeDirection = false;
            double indicatorTravel = 0;
            void OnFrame(object? sender, EventArgs e)
            {
                frames++;
                titleMoved |= _titles.Opacity < .98 && direction * _titleShift.Y > .2;
                detailMoved |= _page.Opacity < .98 && direction * _pageShift.Y > .2;
                indicatorTravel = Math.Max(indicatorTravel, Math.Abs(IndicatorY()));
                indicatorMoved |= indicator.IsVisible && direction * IndicatorY() < -18;
                oppositeDirection |= direction * _pageShift.Y < -.2 || direction * _titleShift.Y < -.2;
            }

            CompositionTarget.Rendering += OnFrame;
            try
            {
                selection.Select();
                await Task.Delay(275);
            }
            finally { CompositionTarget.Rendering -= OnFrame; }

            bool settled = _section == section && indicator.IsVisible &&
                Math.Abs(_page.Opacity - 1) < .001 && Math.Abs(_titles.Opacity - 1) < .001 &&
                Math.Abs(_pageShift.Y) < .001 && Math.Abs(_titleShift.Y) < .001 &&
                Math.Abs(indicator.Opacity - 1) < .001 && Math.Abs(IndicatorY()) < .001;

            return new { frames, titleMoved, detailMoved, indicatorMoved, indicatorTravel, oppositeDirection, settled };
        }
    }

    private bool CornerTintIsEven()
    {
        int width = (int)Math.Ceiling(_chromeRoot.ActualWidth);
        int height = (int)Math.Ceiling(_chromeRoot.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(_chromeRoot);

        byte[] Sample(int x, int y)
        {
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
            return pixel;
        }

        // Blank caption and sidebar areas keep the same tint across each pair.
        return Sample((int)(width * .56), 16).SequenceEqual(Sample((int)(width * .83), 16)) &&
            Sample(75, height - 10).SequenceEqual(Sample(180, height - 10));
    }

    private async Task<object> CheckPaneButtonMotion()
    {
        Activate();
        await Task.Delay(75);
        bool compact = _compactMode;
        bool initial = _paneOpen;
        bool enabled = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        var firstContent = _page.Children[0];
        string section = _section;
        var first = await Observe(!initial);
        var second = await Observe(initial);

        bool reversal = true;
        if (enabled && !compact)
        {
            _paneToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(56);
            double beforeReverse = PaneReveal;
            _paneToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            reversal = beforeReverse is > .03 and < .97 && _paneAnimating &&
                Math.Abs(PaneReveal - beforeReverse) < .1;
            await Task.Delay(280);
            reversal &= _paneOpen == initial && !_paneAnimating && Math.Abs(PaneReveal - (initial ? 1 : 0)) < .001;
        }

        bool pagePreserved = ReferenceEquals(firstContent, _page.Children[0]) && _section == section;
        return new { compact, enabled, first, second, reversal, pagePreserved };

        async Task<object> Observe(bool opens)
        {
            int frames = 0;
            var positions = new HashSet<int>();
            bool correctDirection = true;
            double previous = PaneReveal;
            double firstDetailX = _content.TranslatePoint(new Point(), _shell).X;
            bool detailMoved = false;
            void Record(object? sender, EventArgs e)
            {
                if (!_paneAnimating) return;
                frames++;
                double value = PaneReveal;
                correctDirection &= opens ? value + .005 >= previous : value - .005 <= previous;
                previous = value;
                double position = compact ? _paneShift.X : _sidebarColumn.ActualWidth;
                bool between = compact ? _scrim.Opacity is > .03 and < .97 :
                    position > NavigationRailWidth + 1 && position < OpenPaneWidth - 1;
                if (between) positions.Add((int)Math.Round(position));
                detailMoved |= Math.Abs(_content.TranslatePoint(new Point(), _shell).X - firstDetailX) > 1;
            }

            CompositionTarget.Rendering += Record;
            bool clicked;
            try
            {
                clicked = await ClickWindowControl(_paneToggle);
                await Task.Delay(245);
            }
            finally { CompositionTarget.Rendering -= Record; }

            double expected = compact ? (_minimalMode ? 0 : NavigationRailWidth) :
                (opens ? OpenPaneWidth : NavigationRailWidth);
            bool settled = _paneOpen == opens && !_paneAnimating && Math.Abs(_paneShift.X) < .001 &&
                Math.Abs(_sidebarColumn.ActualWidth - expected) < 1 &&
                _sidebarHeader.IsVisible == opens && _sidebarFooter.IsVisible == opens;
            return new { clicked, opens, frames, correctDirection, intermediatePositions = positions.Count,
                detailMoved, settled };
        }
    }

    private bool RestoreButtonIsInFooter()
    {
        if ((!_compactMode || !_paneOpen) && _compactMode) return false;
        if (_sidebarFooter.Visibility != Visibility.Visible ||
            !ReferenceEquals(_restoreButton.Parent, _sidebarFooter) ||
            _restoreButton.ActualWidth < 120 || _restoreButton.ActualHeight <= 0)
            return false;

        var position = _restoreButton.TransformToAncestor(_root).Transform(new Point(0, 0));
        var statusPosition = _status.TransformToAncestor(_root).Transform(new Point(0, 0));
        return position.X >= 0 && position.X + _restoreButton.ActualWidth <= OpenPaneWidth + 1 &&
            position.Y >= 0 && position.Y + _restoreButton.ActualHeight <= statusPosition.Y + 1 &&
            statusPosition.Y + _status.ActualHeight <= _root.ActualHeight + 1;
    }

    private async Task<bool> CheckRestoreButton()
    {
        if (!RestoreButtonIsInFooter()) return false;
        var peer = new ButtonAutomationPeer(_restoreButton);
        if (peer.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke) return false;
        var hidden = await _client.Send(new() { Command = "hide" });
        var paused = await _client.Send(new() { Command = "pause" });
        invoke.Invoke();
        await Task.Delay(220);
        var restored = await _client.Send(new());
        return _section == "about" && hidden.Hidden && paused.Paused && !restored.Hidden && !restored.Paused;
    }

    private static double ContrastOverBlack(Color text, Color tint)
    {
        static double Linear(double value) =>
            value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        static double Luminance(Color color, double alpha) =>
            0.2126 * Linear(color.R * alpha / 255) +
            0.7152 * Linear(color.G * alpha / 255) +
            0.0722 * Linear(color.B * alpha / 255);

        return (Luminance(tint, tint.A / 255.0) + 0.05) / (Luminance(text, 1) + 0.05);
    }

    private async Task CheckDropdownMaterial(string output, BackdropPreference preset, string name,
        GlassComboBox dropdown, List<object> results)
    {
        dropdown.BringIntoView();
        await Task.Delay(80);
        Activate();
        await Task.Delay(60);
        bool clicked = await ClickWindowControl(dropdown);
        await Task.Delay(80);
        var popup = dropdown.MaterialPopup;
        bool matching = popup is not null &&
            popup.ControllerName == _activeController &&
            popup.NativeMaterial == _nativeMaterial &&
            popup.AppliedPreset == preset;
        results.Add(new
        {
            preset = preset.ToString(),
            name,
            opened = clicked && popup?.IsOpen == true,
            matching,
            independent = popup is not null && popup.Handle != IntPtr.Zero && popup.Handle != _hwnd,
            openOutsideRoot = popup?.IsConstrainedToRootBounds == false,
            tintedSurface = dropdown.HasTintedSurface,
            uniformOutline = dropdown.Template.FindName("Surface", dropdown) is Border
            {
                BorderBrush: SolidColorBrush fill
            } surface && fill.Color == _palette.StrokeBrush.Color &&
                surface.BorderThickness == new Thickness(1) && popup?.HasUniformOutline == true
        });
        if (name == "backdrop" && popup?.IsOpen == true)
        {
            PublishQaCapture(output, $"Popup-{preset}-{(_dark ? "Dark" : "Light")}", popup.Handle);
            await Task.Delay(430);
        }
        dropdown.SetDropDownClosed();
        await Task.Delay(80);
    }

    private async Task<object> CheckWindowResizeTransition()
    {
        BackdropHost.TryGetWindowRect(_hwnd, out var initial);
        bool enabled = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

        bool hiddenInNormalWindow = BackdropHost.IsNativeCaptionHidden(_hwnd);
        bool normalCaptionHover = await CheckCaptionHover();
        bool maximizeClick = await ClickWindowControl(_maximizeButton);
        bool maximizeTint = _resizeTintVisible;
        await Task.Delay(440);
        bool maximized = WindowState == WindowState.Maximized &&
            ReferenceEquals(_chromeRoot.Background, _palette.ContentBrush) && !_resizeTintVisible;

        bool hiddenWhenMaximized = BackdropHost.IsNativeCaptionHidden(_hwnd);
        bool maximizedCaptionHover = await CheckCaptionHover();
        bool restoreClick = await ClickWindowControl(_maximizeButton);
        bool restoreTint = _resizeTintVisible;
        await Task.Delay(440);
        bool restored = WindowState == WindowState.Normal && !_resizeTintVisible &&
            ReferenceEquals(_chromeRoot.Background, _palette.ContentBrush) &&
            BackdropHost.TryGetWindowRect(_hwnd, out var restoredSize) && restoredSize.Equals(initial);

        bool captionMaximize = await ClickWindowControl(_brandLabel, twice: true);
        await Task.Delay(440);
        bool captionMaximized = WindowState == WindowState.Maximized;
        bool captionRestore = await ClickWindowControl(_brandLabel, twice: true);
        await Task.Delay(440);
        bool captionRestored = WindowState == WindowState.Normal &&
            BackdropHost.TryGetWindowRect(_hwnd, out var captionRect) && captionRect.Equals(initial);

        bool hiddenAfterRestore = BackdropHost.IsNativeCaptionHidden(_hwnd);
        return new { enabled, maximizeClick, maximizeTint, maximized, restoreClick, restoreTint, restored,
            captionMaximize, captionMaximized, captionRestore, captionRestored,
            hiddenInNormalWindow, hiddenWhenMaximized, hiddenAfterRestore, normalCaptionHover, maximizedCaptionHover };
    }

    private async Task<bool> CheckCaptionHover()
    {
        if (_maximizeButton.Parent is not Panel panel || !GetCursorPos(out var cursor)) return false;
        var buttons = panel.Children.OfType<Button>().ToArray();
        if (buttons.Length != 3) return false;

        try
        {
            foreach (var button in buttons)
            {
                var point = button.PointToScreen(new Point(button.ActualWidth / 2, 2));
                if (!SetCursorPos((int)point.X, (int)point.Y)) return false;
                await Task.Delay(85);
                var expected = button == buttons[^1] ? _palette.CloseHoverBrush.Color : _palette.CaptionHoverBrush.Color;
                if (!button.IsMouseOver || button.Template.FindName("Bg", button) is not Border fill ||
                    fill.CornerRadius != new CornerRadius(0) || fill.RenderSize != button.RenderSize ||
                    fill.Margin != new Thickness(0) || fill.Background is not SolidColorBrush brush ||
                    brush.Color != expected)
                    return false;
            }
            return true;
        }
        finally { SetCursorPos(cursor.X, cursor.Y); }
    }

    private async Task<bool> CheckNativeRepaint()
    {
        Activate();
        await Task.Delay(80);
        var before = SampleCaption();
        BackdropHost.SendMessageW(_hwnd, BackdropHost.WmNcPaint, new IntPtr(1), IntPtr.Zero);
        await Task.Delay(80);
        return CaptionLooksSame(before);
    }

    private async Task<bool> CheckWindowFocusChanges()
    {
        Activate();
        await Task.Delay(80);
        var before = SampleCaption();
        var focusFixture = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Left = Left + 32,
            Top = Top + 124,
            Width = 120,
            Height = 80,
            Background = Brushes.DimGray
        };

        bool captionIntact;
        try
        {
            focusFixture.Show();
            focusFixture.Activate();
            await Task.Delay(155);
            var fixtureHandle = new WindowInteropHelper(focusFixture).Handle;
            captionIntact = GetForegroundWindow() == fixtureHandle && CaptionLooksSame(before);
            BackdropHost.SendMessageW(_hwnd, BackdropHost.WmNcPaint, new IntPtr(1), IntPtr.Zero);
            await Task.Delay(80);
            captionIntact &= CaptionLooksSame(before);
        }
        finally
        {
            focusFixture.Close();
            Activate();
        }
        await Task.Delay(155);
        return captionIntact && GetForegroundWindow() == _hwnd && CaptionLooksSame(before);
    }

    private async Task<bool> CheckHeldDropdown(GlassComboBox dropdown)
    {
        dropdown.BringIntoView();
        Activate();
        await Task.Delay(125);
        if (!await ClickWindowControl(dropdown) || dropdown.MaterialPopup is not { IsOpen: true } popup ||
            !BackdropHost.TryGetWindowRect(popup.Handle, out var rect) || !GetCursorPos(out var cursor))
            return false;

        var click = new QaScreenPoint(rect.Left + rect.Width / 2,
            rect.Top + (int)Math.Round(22 * BackdropHost.DpiScale(popup.Handle)));
        if (WindowFromPoint(click) != popup.Handle) return false;

        var caption = SampleCaption();
        SetCursorPos(click.X, click.Y);
        bool held;
        try
        {
            MouseEvent(0x0002, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(400);
            held = GetForegroundWindow() == _hwnd && popup.IsOpen && CaptionLooksSame(caption);
        }
        finally
        {
            MouseEvent(0x0004, 0, 0, 0, UIntPtr.Zero);
            SetCursorPos(cursor.X, cursor.Y);
        }
        await Task.Delay(120);
        return held && !popup.IsOpen && dropdown.SelectedIndex == 0;
    }

    private System.Drawing.Color SampleCaption()
    {
        var point = _chromeRoot.PointToScreen(new Point(_chromeRoot.ActualWidth * .57, 18));
        using var image = new System.Drawing.Bitmap(1, 1);
        using var graphics = System.Drawing.Graphics.FromImage(image);
        graphics.CopyFromScreen((int)point.X, (int)point.Y, 0, 0, image.Size,
            System.Drawing.CopyPixelOperation.SourceCopy);
        return image.GetPixel(0, 0);
    }

    private bool CaptionLooksSame(System.Drawing.Color before)
    {
        var after = SampleCaption();
        return Math.Abs(before.R - after.R) + Math.Abs(before.G - after.G) + Math.Abs(before.B - after.B) < 24;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private async Task<bool> ClickWindowControl(FrameworkElement control, bool twice = false)
    {
        var screen = control.PointToScreen(new Point(control.ActualWidth / 2, control.ActualHeight / 2));
        var point = new QaScreenPoint((int)Math.Round(screen.X), (int)Math.Round(screen.Y));
        if (WindowFromPoint(point) != _hwnd || !GetCursorPos(out var cursor)) return false;

        SetCursorPos(point.X, point.Y);
        try
        {
            MouseEvent(0x0002, 0, 0, 0, UIntPtr.Zero);
            MouseEvent(0x0004, 0, 0, 0, UIntPtr.Zero);
            if (twice)
            {
                MouseEvent(0x0002, 0, 0, 0, UIntPtr.Zero);
                MouseEvent(0x0004, 0, 0, 0, UIntPtr.Zero);
            }
            await Task.Delay(85);
            return true;
        }
        finally { SetCursorPos(cursor.X, cursor.Y); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct QaScreenPoint(int X, int Y);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(QaScreenPoint point);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out QaScreenPoint point);
    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", EntryPoint = "mouse_event")]
    private static extern void MouseEvent(uint flags, uint x, uint y, uint data, UIntPtr extra);

    private async Task<bool> InvokeGalleryPreview(ActionKind action)
    {
        var button = _galleryButtons.Single(item => Equals(item.Tag, action));
        var peer = new ButtonAutomationPeer(button);
        if (peer.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke) return false;
        invoke.Invoke();
        await Task.Delay(300);
        return peer.GetName() == action.Chinese(_settings.OutfitId) && (await _client.Send(new())).Action == action;
    }

    private void PublishQaCapture(string output, string name, IntPtr popup = default)
    {
        if (!BackdropHost.TryGetWindowRect(popup == IntPtr.Zero ? _hwnd : popup, out var rect)) return;
        int padding = popup == IntPtr.Zero ? 0 : 12;
        File.WriteAllText(Path.Combine(output, "backdrop-stage.json"), JsonSerializer.Serialize(new
        {
            pid = Environment.ProcessId,
            preset = name,
            popup = popup.ToInt64(),
            x = rect.Left - padding,
            y = rect.Top - padding,
            width = rect.Width + padding * 2,
            height = rect.Height + padding * 2
        }));
    }

    private void Screenshot(string path)
    {
        _chromeRoot.UpdateLayout();
        int width = Math.Max(1, (int)Math.Ceiling(_chromeRoot.ActualWidth * _dpiScale));
        int height = Math.Max(1, (int)Math.Ceiling(_chromeRoot.ActualHeight * _dpiScale));
        var bitmap = new RenderTargetBitmap(width, height, 96 * _dpiScale, 96 * _dpiScale, PixelFormats.Pbgra32);
        bitmap.Render(_chromeRoot);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
