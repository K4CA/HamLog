using System.Windows;
using System.Windows.Input;
using HamLog.App.Infrastructure;
using HamLog.Core.Models;

namespace HamLog.App.Views;

public partial class AssignStationProfileWindow : Window
{
    public AssignStationProfileWindow(int qsoCount, IReadOnlyList<StationProfile> profiles)
    {
        InitializeComponent();

        DescriptionText.Text =
            $"Assign a station callsign and profile to {qsoCount:N0} selected contact{(qsoCount == 1 ? string.Empty : "s")}.";
        ProfileCombo.ItemsSource = profiles;
        ProfileCombo.SelectedItem = profiles.FirstOrDefault(p => p.IsDefault) ?? profiles.FirstOrDefault();

        Loaded += (_, _) => WindowChromeHelper.ApplyDarkWindowFrame(this);
    }

    public AssignProfileDialogResult? Result { get; private set; }

    private void Assign_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileCombo.SelectedItem is not StationProfile profile) return;

        Result = new AssignProfileDialogResult(profile, ResetLotwBox.IsChecked == true);
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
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
