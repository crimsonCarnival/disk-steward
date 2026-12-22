using System.Windows.Media;
using System.Windows.Input;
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

/// <summary>
/// A text box that says what to type while it is empty, and clears with its button or Esc. Ctrl+F goes to the one on
/// the open page. Read-only, it just shows a value, with the hint standing in until there is one.
/// </summary>
public sealed class SearchBox : TextBox
{
    public static readonly DependencyProperty HintProperty =
        DependencyProperty.Register(nameof(Hint), typeof(string), typeof(SearchBox), new PropertyMetadata(""));

    public string Hint { get => (string)GetValue(HintProperty); set => SetValue(HintProperty, value); }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_Clear") is Button clear)
            clear.Click += (_, _) =>
            {
                Clear();
                Focus();
            };
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !IsReadOnly && Text.Length > 0)
        {
            Clear();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    /// <summary>The search box in use below an element, or null when the page has none.</summary>
    public static SearchBox? FindVisible(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { IsVisible: false }) continue;
            if (child is SearchBox { IsReadOnly: false, IsEnabled: true } box) return box;
            if (FindVisible(child) is { } found) return found;
        }
        return null;
    }
}

/// <summary>True when something is selected.</summary>
public sealed class NotNullConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) => value is not null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>True when every value is true.</summary>
public sealed class AllConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) => values.All(v => v is true);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Shows on a button that the work it started is running: a turning ring and a short text in place of its label.
/// The button is busy while <c>Work</c> (what runs now) equals <c>On</c> (what this button starts). Disabling it
/// stays with IsEnabled, because the other buttons of the page have to wait too.
/// </summary>
public static class Busy
{
    public static readonly DependencyProperty OnProperty = DependencyProperty.RegisterAttached(
        "On", typeof(string), typeof(Busy), new PropertyMetadata("", Changed));
    public static readonly DependencyProperty WorkProperty = DependencyProperty.RegisterAttached(
        "Work", typeof(string), typeof(Busy), new PropertyMetadata("", Changed));
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(Busy), new PropertyMetadata(""));

    /// <summary>True on the button whose work runs, so it can look busy instead of unavailable.</summary>
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(Busy), new PropertyMetadata(false));

    public static bool GetIsActive(DependencyObject element) => (bool)element.GetValue(IsActiveProperty);

    /// <summary>Marks a page in the side rail as working.</summary>
    public static readonly DependencyProperty IsPageBusyProperty = DependencyProperty.RegisterAttached(
        "IsPageBusy", typeof(bool), typeof(Busy), new PropertyMetadata(false));

    public static bool GetIsPageBusy(DependencyObject element) => (bool)element.GetValue(IsPageBusyProperty);
    public static void SetIsPageBusy(DependencyObject element, bool value) => element.SetValue(IsPageBusyProperty, value);
    public static string GetOn(DependencyObject element) => (string)element.GetValue(OnProperty);
    public static void SetOn(DependencyObject element, string value) => element.SetValue(OnProperty, value);
    public static string GetWork(DependencyObject element) => (string)element.GetValue(WorkProperty);
    public static void SetWork(DependencyObject element, string value) => element.SetValue(WorkProperty, value);
    public static string GetText(DependencyObject element) => (string)element.GetValue(TextProperty);
    public static void SetText(DependencyObject element, string value) => element.SetValue(TextProperty, value);

    private static void Changed(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not Button button) return;
        var active = GetWork(button) is { Length: > 0 } work && work == GetOn(button);
        button.SetValue(IsActiveProperty, active);
        if (active)
            button.SetResourceReference(ContentControl.ContentTemplateProperty, "BusyContent");
        else button.ClearValue(ContentControl.ContentTemplateProperty);
    }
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
