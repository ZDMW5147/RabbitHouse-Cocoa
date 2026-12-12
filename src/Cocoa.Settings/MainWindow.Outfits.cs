using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Cocoa.Core;

namespace Cocoa.Settings;

internal sealed partial class MainWindow
{
    private sealed record OutfitTile(Button Button, Image Portrait, TextBlock Mark);
    private readonly Dictionary<string, OutfitTile> _outfitTiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BitmapSource> _outfitPortraits = new(StringComparer.Ordinal);
    private bool _changingOutfit;

    private Border BuildOutfitCard()
    {
        var cards = new ResponsiveCards(width => width >= 690 ? 5 : width >= 536 ? 4 :
            width >= 394 ? 3 : width >= 238 ? 2 : 1);
        var panel = new StackPanel();
        var heading = Text("服装", 14, semi: true);
        heading.Margin = new Thickness(0, 0, 0, 12);
        panel.Children.Add(heading);
        panel.Children.Add(cards);
        var card = CardBox(panel, 16);
        IReadOnlyList<OutfitInfo> displayed = [];

        void SyncOutfits(PetSettings settings)
        {
            var outfits = _snapshot.Outfits;
            if (!outfits.SequenceEqual(displayed))
            {
                displayed = outfits;
                cards.Children.Clear();
                _outfitTiles.Clear();
                foreach (var outfit in outfits)
                {
                    var tile = MakeOutfitTile(outfit);
                    _outfitTiles.Add(outfit.Id, tile);
                    cards.Children.Add(tile.Button);
                }
                cards.Reflow();
            }

            UpdateOutfitSelection(settings.OutfitId);
            card.Visibility = outfits.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        SyncOutfits(_settings);
        _syncControls.Add(SyncOutfits);
        return card;
    }

    private OutfitTile MakeOutfitTile(OutfitInfo outfit)
    {
        if (!_outfitPortraits.TryGetValue(outfit.Id, out var portrait))
        {
            portrait = LoadAssetBitmap($"outfit-previews/{outfit.Id}.png");
            _outfitPortraits.Add(outfit.Id, portrait);
        }

        var image = new Image
        {
            Source = portrait,
            Height = 112,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        string label = outfit.Id == "clockwork-rabbit-summer" ? "CLOCKWORK\nRABBIT 夏装" : outfit.Label;
        var caption = Text(label, 12, semi: true);
        caption.Height = 35;
        caption.Margin = new Thickness(0, 5, 0, 0);
        caption.LineHeight = 15;
        caption.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        caption.TextAlignment = TextAlignment.Center;
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        caption.ClipToBounds = true;

        var content = new StackPanel();
        content.Children.Add(image);
        content.Children.Add(caption);
        var mark = new TextBlock
        {
            Text = "\uE73E",
            FontFamily = (FontFamily)Application.Current.Resources["GlassIconFont"],
            FontSize = 12,
            Foreground = _palette.AccentBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        var face = new Grid();
        face.Children.Add(content);
        face.Children.Add(mark);

        var button = new Button
        {
            Style = (Style)Application.Current.Resources["GlassButtonStyle"],
            Content = face,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Card,
            BorderBrush = Stroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 8, 6, 3),
            ToolTip = outfit.Label
        };
        AutomationProperties.SetName(button, outfit.Label);
        button.Click += async (_, _) =>
        {
            if (_loading || _changingOutfit || outfit.Id == _settings.OutfitId) return;
            _changingOutfit = true;
            try { await Command("outfit", value: outfit.Id); }
            finally { _changingOutfit = false; }
        };
        return new OutfitTile(button, image, mark);
    }

    private void UpdateOutfitSelection(string outfitId)
    {
        foreach (var (id, tile) in _outfitTiles)
        {
            bool selected = id == outfitId;
            var visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            if (tile.Mark.Visibility == visibility) continue;

            tile.Button.BorderBrush = selected ? _palette.AccentBrush : Stroke;
            tile.Mark.Visibility = visibility;
            AutomationProperties.SetItemStatus(tile.Button, selected ? "当前服装" : "");
            tile.Mark.BeginAnimation(OpacityProperty, null);
            if (selected && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
            {
                tile.Mark.BeginAnimation(OpacityProperty, new DoubleAnimation(.25, 1,
                    TimeSpan.FromMilliseconds(130)) { FillBehavior = FillBehavior.Stop });
            }
        }
    }
}
