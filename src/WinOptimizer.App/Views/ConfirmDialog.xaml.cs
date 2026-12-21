using System.Windows;

namespace WinOptimizer.App.Views;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string message, string confirm)
    {
        InitializeComponent();
        Title = title;
        Message.Text = message;
        Accept.Content = confirm;
        // A screen reader reads the question first; the safe choice keeps the keyboard focus.
        Loaded += (_, _) => Cancel.Focus();
    }

    public static bool Ask(Window? owner, string title, string message) => Ask(owner, title, message, Loc.T("dialog.confirm"));

    public static bool Ask(Window? owner, string title, string message, string confirm)
    {
        var dialog = new ConfirmDialog(title, message, confirm);
        // A dialog without an owner can open behind the app.
        owner ??= Application.Current?.MainWindow;
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return dialog.ShowDialog() == true;
    }

    private void OnAccept(object sender, RoutedEventArgs e) => DialogResult = true;
}
