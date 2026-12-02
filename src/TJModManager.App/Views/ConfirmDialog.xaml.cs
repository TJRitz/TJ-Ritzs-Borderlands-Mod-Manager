using System.Windows;

namespace TJModManager.App.Views;

/// <summary>Themed replacement for MessageBox (editor rule: never stock dialogs).</summary>
public partial class ConfirmDialog : Window
{
    private ConfirmDialog()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Shows a themed confirm dialog. Returns true when the confirm button
    /// is chosen. Pass cancelText: null for a single-button notice.
    /// </summary>
    public static bool Show(string title, string body, string confirmText, string? cancelText = "Cancel")
    {
        var dialog = new ConfirmDialog
        {
            Owner = Application.Current?.MainWindow,
        };
        dialog.TitleText.Text = title;
        dialog.BodyText.Text = body;
        dialog.ConfirmButton.Content = confirmText;
        if (cancelText is null)
        {
            dialog.CancelButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            dialog.CancelButton.Content = cancelText;
        }
        return dialog.ShowDialog() == true;
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
