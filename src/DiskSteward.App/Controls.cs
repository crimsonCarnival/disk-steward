using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace DiskSteward.App;

public sealed class CompactWindowConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double width && width > 0 && width < 980;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Lays children side by side, each taking its Share (0 to 1) of the width.</summary>
public sealed class ProportionalPanel : Panel
{
    public static readonly DependencyProperty ShareProperty = DependencyProperty.RegisterAttached(
        "Share", typeof(double), typeof(ProportionalPanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static double GetShare(DependencyObject element) => (double)element.GetValue(ShareProperty);
    public static void SetShare(DependencyObject element, double value) => element.SetValue(ShareProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement child in InternalChildren) child.Measure(availableSize);
        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var x = 0.0;
        foreach (UIElement child in InternalChildren)
        {
            var width = finalSize.Width * GetShare(child);
            child.Arrange(new Rect(x, 0, Math.Max(0, width - 2), finalSize.Height));
            x += width;
        }
        return finalSize;
    }
}

/// <summary>Picks the theme brush named after the value, such as a file category or a drive area.</summary>
public sealed class CategoryBrushConverter : IValueConverter
{
    public string Prefix { get; set; } = "Brush.Category.";

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Application.Current.FindResource($"{Prefix}{value}");

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
