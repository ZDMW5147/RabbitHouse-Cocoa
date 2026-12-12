using System.Windows;
using System.Windows.Controls;

namespace Cocoa.Settings;

/// <summary>
/// Responsive WPF Grid that reflows child cards across 1..N equal columns without recreating controls,
/// preserving keyboard focus during window resize.
/// </summary>
internal sealed class ResponsiveCards : Grid
{
    private readonly Func<double, int> _columnsAtWidth;
    private readonly double _gap;

    public ResponsiveCards(Func<double, int> columnsAtWidth, double gap = 10)
    {
        _columnsAtWidth = columnsAtWidth;
        _gap = gap;
        SizeChanged += (_, _) => Reflow();
    }

    public void Reflow()
    {
        int columns = Math.Max(1, _columnsAtWidth(ActualWidth));
        int count = Children.Count;
        int rows = Math.Max(1, (count + columns - 1) / columns);

        if (ColumnDefinitions.Count != columns)
        {
            ColumnDefinitions.Clear();
            for (int i = 0; i < columns; i++)
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        if (RowDefinitions.Count != rows)
        {
            RowDefinitions.Clear();
            for (int i = 0; i < rows; i++)
                RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        int index = 0;
        foreach (var child in Children.OfType<FrameworkElement>())
        {
            int row = index / columns;
            int column = index++ % columns;
            if (GetRow(child) != row) SetRow(child, row);
            if (GetColumn(child) != column) SetColumn(child, column);
            var margin = new Thickness(column > 0 ? _gap : 0, row > 0 ? _gap : 0, 0, 0);
            if (child.Margin != margin) child.Margin = margin;
        }
    }
}
