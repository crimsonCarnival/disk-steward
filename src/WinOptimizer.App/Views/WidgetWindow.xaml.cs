using System.Windows;
using System.Windows.Input;
using WinOptimizer.App.ViewModels;

namespace WinOptimizer.App.Views;

/// <summary>A small window showing live readings. It only opens the app; it never changes anything.</summary>
public partial class WidgetWindow : Window
{
    private readonly MonitorViewModel _model;
    private readonly Action<bool> _open;

    public WidgetWindow(MonitorViewModel model, Action<bool> open)
    {
        InitializeComponent();
        DataContext = _model = model;
        _open = open;
        var area = SystemParameters.WorkArea;
        // A remembered position from a screen that is no longer there is ignored.
        var saved = model.Settings is { WidgetLeft: { } l, WidgetTop: { } t }
            && l >= SystemParameters.VirtualScreenLeft && t >= SystemParameters.VirtualScreenTop
            && l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 40
            && t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40;
        Left = saved ? model.Settings.WidgetLeft!.Value : area.Right - Width - 16;
        Top = saved ? model.Settings.WidgetTop!.Value : area.Top + 16;
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        DragMove();
        _model.MoveWidget(Left, Top);
    }

    /// <summary>Alt with the arrow keys moves the widget without a mouse.</summary>
    private void OnKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Alt) return;
        var (x, y) = e.SystemKey switch
        {
            Key.Left => (-20, 0), Key.Right => (20, 0), Key.Up => (0, -20), Key.Down => (0, 20), _ => (0, 0),
        };
        if ((x, y) == (0, 0)) return;
        (Left, Top) = (Left + x, Top + y);
        _model.MoveWidget(Left, Top);
        e.Handled = true;
    }

    private void OnClose(object sender, RoutedEventArgs e) => _model.WidgetOn = false;

    private void OnOpen(object sender, RoutedEventArgs e) => _open(false);

    private void OnPreview(object sender, RoutedEventArgs e) => _open(true);
}
