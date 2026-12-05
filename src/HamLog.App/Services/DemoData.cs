using HamLog.Core.Data;
using HamLog.Core.Models;

namespace HamLog.App.Services;

public static class DemoData
{
    private sealed record DemoQso(
        int DaysAgo,
        int Hour,
        int Minute,
        string Call,
        string Band,
        double Frequency,
        string Mode,
        string RstSent,
        string RstReceived,
        string Name,
        string Qth,
        string Grid,
        string Country,
        string? State,
        bool Confirmed,
        bool Uploaded,
        string Source,
        string? Notes = null,
        string? PotaRef = null,
        bool UsePreviousCall = false);

    private static readonly DemoQso[] Contacts =
    [
        new(0, 18, 42, "K1ABC", "20m", 14.074, "FT8", "-10", "-12", "Tom", "Boston", "FN42", "United States", "MA", false, true, "WSJT-X", "Strong signal on the long path."),
        new(0, 12, 15, "W1AW", "40m", 7.028, "CW", "599", "599", "Hiram", "Newington", "FN31", "United States", "CT", true, true, "Manual"),
        new(1, 16, 3, "DL1ABC", "20m", 14.074, "FT8", "+02", "-08", "Jürgen", "Munich", "JN58", "Germany", null, true, true, "WSJT-X"),
        new(1, 19, 22, "VE3ABC", "17m", 18.1, "FT8", "-04", "-11", "Megan", "Ottawa", "FN25", "Canada", "ON", false, true, "WSJT-X"),
        new(2, 22, 10, "JA1XYZ", "15m", 21.074, "FT8", "-12", "-16", "Kenji", "Tokyo", "PM95", "Japan", null, true, true, "WSJT-X"),
        new(2, 14, 32, "F5ABC", "20m", 14.25, "SSB", "59", "57", "Camille", "Lyon", "JN25", "France", null, false, false, "Manual"),
        new(3, 8, 45, "VK2ABC", "20m", 14.074, "FT8", "-15", "-13", "Oliver", "Sydney", "QF56", "Australia", "NSW", true, true, "WSJT-X"),
        new(4, 21, 8, "EA5ABC", "30m", 10.115, "CW", "579", "569", "Sergio", "Valencia", "IM99", "Spain", null, false, false, "Manual", "Paddle key, slightly chirpy."),
        new(5, 3, 11, "OH2ABC", "40m", 7.0475, "FT4", "-08", "-14", "Aino", "Helsinki", "KP20", "Finland", null, false, true, "WSJT-X"),
        new(6, 17, 55, "PY2ABC", "10m", 28.074, "FT8", "-03", "-09", "Rafael", "São Paulo", "GG66", "Brazil", "SP", false, false, "WSJT-X"),
        new(7, 5, 40, "ZL1ABC", "20m", 14.2, "SSB", "58", "55", "Tane", "Auckland", "RF73", "New Zealand", null, true, true, "Manual"),
        new(8, 23, 12, "KH6ABC", "15m", 21.03, "CW", "559", "579", "Leilani", "Honolulu", "BL11", "United States", "HI", false, false, "Manual"),
        new(9, 13, 5, "UA9ABC", "20m", 14.074, "FT8", "-09", "-07", "Dmitri", "Yekaterinburg", "MO05", "Russia", null, false, true, "WSJT-X"),
        new(10, 15, 22, "9A1ABC", "17m", 18.1, "FT8", "-11", "-18", "Ivan", "Zagreb", "JN75", "Croatia", null, false, false, "WSJT-X"),
        new(12, 1, 30, "W1AW", "80m", 3.85, "SSB", "59", "59", "Hiram", "Newington", "FN31", "United States", "CT", true, true, "Manual", null, "US-0001"),
        new(420, 20, 18, "DL1ABC", "40m", 7.074, "FT8", "-07", "-10", "Jürgen", "Munich", "JN58", "Germany", null, true, true, "ADIF", "Logged under previous callsign.", null, UsePreviousCall: true),
        new(450, 0, 12, "N0ABC", "6m", 50.313, "FT8", "-16", "-20", "Casey", "Denver", "DM79", "United States", "CO", false, false, "ADIF", "First 6m opening of the season.", null, UsePreviousCall: true),
        new(480, 6, 50, "S51ABC", "20m", 14.03, "CW", "599", "579", "Maja", "Ljubljana", "JN76", "Slovenia", null, true, true, "ADIF", "Historical CW contact.", null, UsePreviousCall: true),
    ];

    public static async Task<(int ProfilesAdded, int QsosAdded)> SeedAsync(
        ILogbookRepository repository,
        IStationProfileRepository profiles,
        CancellationToken cancellationToken = default)
    {
        var profilesAdded = 0;
        var existingProfiles = await profiles.GetAllAsync(cancellationToken).ConfigureAwait(false);
        StationProfile primary;
        StationProfile previous;

        if (existingProfiles.Count == 0)
        {
            primary = new StationProfile
            {
                Name = "Home",
                Callsign = "W1AW",
                OperatorCallsign = "W1AW",
                GridSquare = "FN31",
                TqslStationLocation = "W1AW-Newington",
                ActiveFromUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                IsDefault = true,
                Notes = "Current primary callsign.",
            };
            primary.Id = await profiles.AddAsync(primary, cancellationToken).ConfigureAwait(false);
            profilesAdded++;

            previous = new StationProfile
            {
                Name = "Previous Call",
                Callsign = "N1OLD",
                OperatorCallsign = "N1OLD",
                GridSquare = "FN42",
                TqslStationLocation = "N1OLD-Boston",
                ActiveFromUtc = new DateTime(2018, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                ActiveToUtc = new DateTime(2024, 12, 31, 0, 0, 0, DateTimeKind.Utc),
                IsDefault = false,
                Notes = "Previous callsign logged in LoTW.",
            };
            previous.Id = await profiles.AddAsync(previous, cancellationToken).ConfigureAwait(false);
            profilesAdded++;
        }
        else
        {
            primary = existingProfiles.FirstOrDefault(p => p.IsDefault) ?? existingProfiles[0];
            previous = existingProfiles.FirstOrDefault(p => p.Id != primary.Id) ?? primary;
        }

        var existing = await repository.CountAsync(cancellationToken).ConfigureAwait(false);
        if (existing > 0) return (profilesAdded, 0);

        var now = DateTime.UtcNow;
        var qsos = new List<Qso>(Contacts.Length);

        foreach (var contact in Contacts)
        {
            var profile = contact.UsePreviousCall ? previous : primary;
            var qsoDate = now.Date.AddDays(-contact.DaysAgo).AddHours(contact.Hour).AddMinutes(contact.Minute);
            var sentDate = qsoDate.AddDays(1).Date;
            var confirmedDate = qsoDate.AddDays(3).Date;

            var qso = new Qso
            {
                Callsign = contact.Call,
                QsoDateUtc = qsoDate,
                Band = contact.Band,
                FrequencyMhz = contact.Frequency,
                Mode = contact.Mode,
                RstSent = contact.RstSent,
                RstReceived = contact.RstReceived,
                Name = contact.Name,
                Qth = contact.Qth,
                GridSquare = contact.Grid,
                Country = contact.Country,
                State = contact.State,
                Notes = contact.Notes,
                PotaRef = contact.PotaRef,
                MyCallsign = profile.Callsign,
                MyGridSquare = profile.GridSquare,
                Operator = profile.EffectiveOperator,
                StationProfileId = profile.Id,
                TxPower = contact.Mode is "FT8" or "FT4" ? 50 : 100,
                Source = contact.Source,
                QsoDateOffUtc = qsoDate.AddMinutes(contact.Mode is "FT8" or "FT4" ? 1 : 4),
                LotwQslSent = contact.Uploaded || contact.Confirmed ? "Y" : null,
                LotwQslSentDate = contact.Uploaded || contact.Confirmed ? sentDate : null,
                LotwQslReceived = contact.Confirmed ? "Y" : null,
                LotwQslReceivedDate = contact.Confirmed ? confirmedDate : null,
                QslReceived = null,
            };

            if (contact.Confirmed)
            {
                qso.Comment = "LoTW confirmation received.";
            }
            else if (contact.Uploaded)
            {
                qso.Comment = "Uploaded to LoTW; confirmation pending.";
            }

            qsos.Add(qso);
        }

        var qsosAdded = await repository.AddRangeAsync(qsos, skipDuplicates: true, cancellationToken).ConfigureAwait(false);
        return (profilesAdded, qsosAdded);
    }
}
