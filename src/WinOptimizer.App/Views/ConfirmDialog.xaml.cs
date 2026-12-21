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
    }

    public static bool Ask(Window owner, string title, string message) =>
        new ConfirmDialog(title, message, Loc.T("dialog.confirm")) { Owner = owner }.ShowDialog() == true;

    private void OnAccept(object sender, RoutedEventArgs e) => DialogResult = true;
}
