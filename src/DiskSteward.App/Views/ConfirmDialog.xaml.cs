using System.Windows;
using System.Windows.Input;

namespace DiskSteward.App.Views;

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
        return ShowOwned(owner, dialog);
    }

    public static void Inform(Window? owner, string title, string message)
    {
        var dialog = new ConfirmDialog(title, message, Loc.T("dialog.close"));
        dialog.Cancel.Visibility = Visibility.Collapsed;
        dialog.Cancel.IsCancel = false;
        dialog.Accept.IsDefault = true;
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close();
        };
        dialog.Loaded += (_, _) => dialog.Accept.Focus();
        ShowOwned(owner, dialog);
    }

    private static bool ShowOwned(Window? owner, ConfirmDialog dialog)
    {
        // A dialog without an owner can open behind the app.
        owner ??= Application.Current?.MainWindow;
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return dialog.ShowDialog() == true;
    }

    private void OnAccept(object sender, RoutedEventArgs e) => DialogResult = true;
}
