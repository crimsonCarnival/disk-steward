using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Automation;

namespace DiskSteward.App.Views;

/// <summary>
/// Round caption buttons drawn by the app. Windows is told the green circle is the real maximize button,
/// so hovering it still opens Snap Layouts on Windows 11.
/// </summary>
internal sealed class TitleBar
{
    private const int NcHitTest = 0x0084, NcLeftDown = 0x00A1, NcLeftUp = 0x00A2, NcMouseLeave = 0x02A2;
    private const int MaximizeButton = 9;

    private readonly Window _window;
    private readonly FrameworkElement _root;
    private readonly Panel _buttons;
    private readonly Button _maximize;
    private bool _overMaximize;

    private TitleBar(Window window, FrameworkElement root, Panel buttons, Button minimize, Button maximize, Button close)
    {
        _window = window;
        _root = root;
        _buttons = buttons;
        _maximize = maximize;

        minimize.Click += (_, _) => SystemCommands.MinimizeWindow(window);
        maximize.Click += (_, _) => ToggleMaximize();
        close.Click += (_, _) => SystemCommands.CloseWindow(window);
        buttons.MouseEnter += (_, _) => ShowGlyphs();
        buttons.MouseLeave += (_, _) => ShowGlyphs();
        window.StateChanged += (_, _) => OnStateChanged();
        // The name follows a language switch. Loc lives for the whole app, so let go when the window closes.
        PropertyChangedEventHandler relabel = (_, _) => OnStateChanged();
        Loc.Instance.PropertyChanged += relabel;
        window.Closed += (_, _) => Loc.Instance.PropertyChanged -= relabel;
        if (new WindowInteropHelper(window).Handle is var handle && handle != IntPtr.Zero) HwndSource.FromHwnd(handle)?.AddHook(Hook);
        else window.SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.AddHook(Hook);
        OnStateChanged();
    }

    public static void Attach(Window window, FrameworkElement root, Panel buttons, Button minimize, Button maximize, Button close) =>
        _ = new TitleBar(window, root, buttons, minimize, maximize, close);

    private void ToggleMaximize()
    {
        if (_window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(_window);
        else SystemCommands.MaximizeWindow(_window);
    }

    private void OnStateChanged()
    {
        var maximized = _window.WindowState == WindowState.Maximized;
        // A maximized window without a system frame overhangs the screen by its resize border.
        _root.Margin = maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        _maximize.Tag = maximized ? "\uE923" : "\uE922";
        var name = Loc.T(maximized ? "caption.restore" : "caption.maximize");
        AutomationProperties.SetName(_maximize, name);
        _maximize.ToolTip = name;
    }

    /// <summary>macOS shows the symbols while the pointer is over any of the three.</summary>
    private void ShowGlyphs() => _buttons.Tag = _buttons.IsMouseOver || _overMaximize ? "hover" : null;

    private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case NcHitTest:
                var over = IsOverMaximize(lParam);
                if (over != _overMaximize) { _overMaximize = over; ShowGlyphs(); }
                if (!over) return IntPtr.Zero;
                handled = true;
                return MaximizeButton;
            case NcLeftDown when wParam == MaximizeButton:
                handled = true;
                return IntPtr.Zero;
            case NcLeftUp when wParam == MaximizeButton:
                handled = true;
                ToggleMaximize();
                return IntPtr.Zero;
            case NcMouseLeave:
                if (_overMaximize) { _overMaximize = false; ShowGlyphs(); }
                return IntPtr.Zero;
            default:
                return IntPtr.Zero;
        }
    }

    private bool IsOverMaximize(IntPtr lParam)
    {
        if (!_maximize.IsVisible || PresentationSource.FromVisual(_maximize) is null) return false;
        var value = lParam.ToInt64();
        var screen = new Point((short)(value & 0xFFFF), (short)((value >> 16) & 0xFFFF));
        var point = _maximize.PointFromScreen(screen);
        return point.X >= 0 && point.Y >= 0 && point.X < _maximize.ActualWidth && point.Y < _maximize.ActualHeight;
    }
}
