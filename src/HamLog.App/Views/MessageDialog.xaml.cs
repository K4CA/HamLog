using System.Windows;
using System.Windows.Input;
using HamLog.App.Infrastructure;

namespace HamLog.App.Views;

public partial class MessageDialog : Window
{
    public MessageDialog(string title, string message, string primaryText, string? cancelText, bool dangerous)
    {
        InitializeComponent();

        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        PrimaryButton.Content = primaryText;
        CancelButton.Content = cancelText ?? "Cancel";
        CancelButton.Visibility = cancelText is null ? Visibility.Collapsed : Visibility.Visible;
        PrimaryButton.Style = (Style)FindResource(dangerous ? "DangerButtonStyle" : "PrimaryButtonStyle");

        Loaded += (_, _) =>
        {
            WindowChromeHelper.ApplyDarkWindowFrame(this);
            PrimaryButton.Focus();
        };
    }

    public static bool Confirm(Window? owner, string title, string message, string confirmText, string cancelText = "Cancel")
    {
        var dialog = new MessageDialog(title, message, confirmText, cancelText, dangerous: true);
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        return dialog.ShowDialog() == true;
    }

    public static void ShowInfo(Window? owner, string title, string message)
    {
        var dialog = new MessageDialog(title, message, "OK", null, dangerous: false);
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        dialog.ShowDialog();
    }

    public static void ShowError(Window? owner, string title, string message)
    {
        var dialog = new MessageDialog(title, message, "Close", null, dangerous: false);
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        dialog.ShowDialog();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
        }
    }
}
