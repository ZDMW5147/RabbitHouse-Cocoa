using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Cocoa.Core;

namespace Cocoa.Settings;

internal sealed partial class MainWindow
{
    private readonly List<Button> _galleryButtons = [];
    private Button? _galleryResume;

    private void BuildGallery()
    {
        PageTitle("动作图鉴", "选择一个动作，在桌面上试播。");
        _galleryResume = Btn("已暂停 · 继续活动", () => Command("pause"));
        _galleryResume.HorizontalAlignment = HorizontalAlignment.Left;
        _galleryResume.Margin = new Thickness(0, 0, 0, 14);
        _galleryResume.Visibility = Visibility.Collapsed;
        _page.Children.Add(_galleryResume);

        AddGalleryGroup("休息", ActionKind.Sit, ActionKind.LegSwing, ActionKind.Yawn,
            ActionKind.Doze, ActionKind.Sleep, ActionKind.Wake, ActionKind.Stretch);
        AddGalleryGroup("桌面日常", ActionKind.Idle, ActionKind.Look, ActionKind.Tilt,
            ActionKind.UseComputer, ActionKind.UsePhone, ActionKind.Tidy, ActionKind.Daydream,
            ActionKind.Walk, ActionKind.Run, ActionKind.Turn, ActionKind.Jump, ActionKind.ClimbUp, ActionKind.ClimbDown,
            ActionKind.Wave, ActionKind.Groom);
        AddGalleryGroup("表情与反应", ActionKind.Happy, ActionKind.Shy, ActionKind.Confused, ActionKind.Proud,
            ActionKind.Angry, ActionKind.Sad, ActionKind.Stumble, ActionKind.BrushOff, ActionKind.GuardWaist, ActionKind.TickleFlee,
            ActionKind.Backstep, ActionKind.Surprised, ActionKind.Dizzy, ActionKind.CatchBreath);
    }

    private void AddGalleryGroup(string title, params ActionKind[] actions)
    {
        var heading = AddSectionGap(SectionHeading(title), 10);
        var cards = new ResponsiveCards(width => width >= 640 ? 3 : width >= 370 ? 2 : 1);
        foreach (var action in actions)
        {
            string label = action.Chinese(_settings.OutfitId);
            var button = Btn(label, () => Command("action", action));
            button.Tag = action;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(14, 10, 14, 10);
            button.MinHeight = 43;
            AutomationProperties.SetName(button, label);

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = label,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            var play = new TextBlock
            {
                Text = "\uE768",
                FontFamily = (FontFamily)Application.Current.Resources["GlassIconFont"],
                FontSize = 11,
                Opacity = .65,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(play, 1);
            row.Children.Add(play);
            button.Content = row;
            cards.Children.Add(button);
            _galleryButtons.Add(button);
        }
        cards.Reflow();
        _page.Children.Add(heading);
        _page.Children.Add(AddSectionGap(cards));
    }

    private void UpdateGalleryState()
    {
        if (_galleryResume is not { } resume) return;
        resume.Visibility = _snapshot.Paused ? Visibility.Visible : Visibility.Collapsed;
        bool canPreview = _ready && !_snapshot.Paused;
        foreach (var button in _galleryButtons)
        {
            if (button.IsEnabled != canPreview) button.IsEnabled = canPreview;
            if (button.Tag is ActionKind action && action is (ActionKind.UsePhone or ActionKind.UseComputer) &&
                button.Content is Grid row &&
                row.Children[0] is TextBlock text)
            {
                string label = action.Chinese(_settings.OutfitId);
                if (text.Text == label) continue;
                text.Text = label;
                AutomationProperties.SetName(button, label);
            }
        }
    }
}
