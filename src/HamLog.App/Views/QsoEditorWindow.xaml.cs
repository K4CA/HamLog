using System.Windows;
using System.Windows.Input;
using HamLog.App.Infrastructure;
using HamLog.App.ViewModels;
using HamLog.Core.Models;

namespace HamLog.App.Views;

public partial class QsoEditorWindow : Window
{
    public QsoEditorWindow(QsoDefaults defaults, Qso? existing, IReadOnlyList<StationProfile>? profiles = null)
    {
        InitializeComponent();
        ViewModel = new QsoEditorViewModel(defaults, existing, profiles);
        DataContext = ViewModel;

        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(Width, Math.Max(MinWidth, workArea.Width - 60));
        Height = Math.Min(Height, Math.Max(MinHeight, workArea.Height - 60));

        Loaded += (_, _) =>
        {
            WindowChromeHelper.ApplyDarkWindowFrame(this);
            CallsignBox.Focus();
            CallsignBox.SelectAll();
        };
    }

    public QsoEditorViewModel ViewModel { get; }

    public Qso? Result { get; private set; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.TryBuild(out var qso, out _)) return;

        Result = qso;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Now_Click(object sender, RoutedEventArgs e)
    {
        var now = DateTime.UtcNow;
        ViewModel.DateText = now.ToString("yyyy-MM-dd");
        ViewModel.TimeText = now.ToString("HH:mm:ss");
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
