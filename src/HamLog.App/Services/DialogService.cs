using System.Windows;
using HamLog.App.Infrastructure;
using HamLog.App.Views;
using HamLog.Core.Models;

namespace HamLog.App.Services;

public sealed class DialogService : IDialogService
{
    private readonly Func<QsoDefaults> _defaults;
    private readonly Func<IReadOnlyList<StationProfile>> _profiles;

    public DialogService(Func<QsoDefaults> defaults, Func<IReadOnlyList<StationProfile>>? profiles = null)
    {
        _defaults = defaults;
        _profiles = profiles ?? (() => []);
    }

    public Qso? ShowQsoEditor(Qso? existing)
    {
        var window = new QsoEditorWindow(_defaults(), existing, _profiles());
        SetOwner(window);
        return window.ShowDialog() == true ? window.Result : null;
    }

    public StationProfile? ShowStationProfileEditor(StationProfile? existing)
    {
        var defaultToActive = existing is null && _profiles().Count == 0;
        var window = new StationProfileEditorWindow(existing, defaultToActive);
        SetOwner(window);
        return window.ShowDialog() == true ? window.Result : null;
    }

    public AssignProfileDialogResult? ShowAssignStationProfile(
        int qsoCount,
        IReadOnlyList<StationProfile> profiles)
    {
        var window = new AssignStationProfileWindow(qsoCount, profiles);
        SetOwner(window);
        return window.ShowDialog() == true ? window.Result : null;
    }

    public bool Confirm(string title, string message, string confirmText = "Delete", string cancelText = "Cancel") =>
        MessageDialog.Confirm(Application.Current?.MainWindow, title, message, confirmText, cancelText);

    public void ShowInfo(string title, string message) =>
        MessageDialog.ShowInfo(Application.Current?.MainWindow, title, message);

    public void ShowError(string title, string message) =>
        MessageDialog.ShowError(Application.Current?.MainWindow, title, message);

    private static void SetOwner(Window window)
    {
        var owner = Application.Current?.MainWindow;
        if (owner is { IsVisible: true } && !ReferenceEquals(owner, window)) window.Owner = owner;
    }
}
