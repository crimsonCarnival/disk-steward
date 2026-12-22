using System.Windows;
using System.Windows.Controls;

namespace DiskSteward.App.Views;

/// <summary>The round caption buttons, shared by the main window and its dialogs.</summary>
public partial class CaptionBar : UserControl
{
    public static readonly DependencyProperty CaptionProperty =
        DependencyProperty.Register(nameof(Caption), typeof(string), typeof(CaptionBar));

    public static readonly DependencyProperty DetailProperty =
        DependencyProperty.Register(nameof(Detail), typeof(string), typeof(CaptionBar));

    private bool _attached;

    /// <summary>Text shown in the middle of the bar. Unset, it follows the window title.</summary>
    public string? Caption
    {
        get => (string?)GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    /// <summary>Facts shown after the caption. Null shows none.</summary>
    public string? Detail
    {
        get => (string?)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    public CaptionBar()
    {
        InitializeComponent();
        Loaded += (_, _) => Attach();
    }

    private void Attach()
    {
        if (_attached || Window.GetWindow(this) is not { Content: FrameworkElement root } window) return;
        _attached = true;
        if (ReadLocalValue(CaptionProperty) == DependencyProperty.UnsetValue)
            SetBinding(CaptionProperty, new System.Windows.Data.Binding(nameof(Window.Title)) { Source = window });
        // Show only what the window allows, as Windows does.
        // A dialog without a taskbar button could not be brought back, and its owner stays blocked meanwhile.
        if (window.ResizeMode == ResizeMode.NoResize || !window.ShowInTaskbar) MinimizeButton.Visibility = Visibility.Collapsed;
        if (window.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize) MaximizeButton.Visibility = Visibility.Collapsed;
        TitleBar.Attach(window, root, MinimizeButton, MaximizeButton, CloseButton);
    }
}
