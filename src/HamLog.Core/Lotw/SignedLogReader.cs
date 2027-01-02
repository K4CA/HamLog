using System.Globalization;
using System.IO.Compression;
using System.Text;
using HamLog.Core.Adif;
using HamLog.Core.Models;
using HamLog.Core.Util;

namespace HamLog.Core.Lotw;

/// <summary>Reads a signed .tq8 file to find out which contacts TQSL actually included in it.</summary>
public static class SignedLogReader
{
    /// <summary>
    /// Returns the contacts that are present in the signed file. Contacts are compared by callsign, band
    /// and start time; mode is left out because TQSL may translate it. Contacts that cannot be told apart
    /// are only returned when all of them were signed. An unreadable file yields no contacts.
    /// </summary>
    public static IReadOnlyList<Qso> FindSigned(string tq8Path, IEnumerable<Qso> candidates)
    {
        var signedCounts = ReadContactCounts(tq8Path);
        return candidates
            .GroupBy(q => Key(q.Callsign, q.Band, q.QsoDateUtc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)))
            .Where(group => signedCounts.GetValueOrDefault(group.Key) >= group.Count())
            .SelectMany(group => group)
            .ToList();
    }

    private static Dictionary<string, int> ReadContactCounts(string tq8Path)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        string text;
        try
        {
            using var gzip = new GZipStream(File.OpenRead(tq8Path), CompressionMode.Decompress);
            // Lengths in the file count bytes, so decode one byte to one character.
            using var reader = new StreamReader(gzip, Encoding.Latin1);
            text = reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return counts;
        }

        foreach (var record in AdifReader.Read(text).Records)
        {
            if (!string.Equals(record.Get("REC_TYPE"), "tCONTACT", StringComparison.OrdinalIgnoreCase)) continue;

            // Dates look like 2026-01-31 and times like 23:59:00Z.
            var timestamp = new string($"{record.Get("QSO_DATE")}{record.Get("QSO_TIME")}".Where(char.IsAsciiDigit).ToArray());
            var key = Key(record.Get("CALL"), record.Get("BAND"), timestamp);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        return counts;
    }

    private static string Key(string? callsign, string? band, string timestamp) =>
        $"{callsign?.Trim().ToUpperInvariant()}|{BandPlanner.Normalize(band)}|{timestamp}";
}
