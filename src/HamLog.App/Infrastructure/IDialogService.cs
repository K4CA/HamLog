using HamLog.Core.Models;

namespace HamLog.App.Infrastructure;

public sealed record AssignProfileDialogResult(StationProfile Profile, bool ResetLotwSent);

public interface IDialogService
{
    Qso? ShowQsoEditor(Qso? existing);

    StationProfile? ShowStationProfileEditor(StationProfile? existing);

    AssignProfileDialogResult? ShowAssignStationProfile(
        int qsoCount,
        IReadOnlyList<StationProfile> profiles);

    bool Confirm(string title, string message, string confirmText = "Delete", string cancelText = "Cancel");

    void ShowInfo(string title, string message);

    void ShowError(string title, string message);
}
