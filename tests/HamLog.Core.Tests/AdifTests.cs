using HamLog.Core.Adif;
using HamLog.Core.Models;
using HamLog.Core.Util;

namespace HamLog.Core.Tests;

public class AdifTests
{
    [Fact]
    public void ParsesHeaderAndMultipleRecords()
    {
        const string text = """
            <ADIF_VER:5>3.1.4
            <PROGRAMID:6>HamLog
            <EOH>

            <CALL:5>K1ABC<QSO_DATE:8>20260101<TIME_ON:6>120000<BAND:3>20m<MODE:3>FT8<EOR>
            <CALL:4>W1AW<QSO_DATE:8>20260102<TIME_ON:4>0930<BAND:3>40m<MODE:2>CW<NAME:4>Jörg<EOR>
            """;

        var document = AdifReader.Read(text);

        Assert.Equal("3.1.4", document.Header.Get("ADIF_VER"));
        Assert.Equal(2, document.Records.Count);
        Assert.Equal("K1ABC", document.Records[0].Get("CALL"));
        Assert.Equal("Jörg", document.Records[1].Get("NAME"));
        Assert.Empty(document.Warnings);
    }

    [Fact]
    public void LengthDelimitedValueCanContainTagCharacters()
    {
        const string text = "<CALL:5>K1ABC<COMMENT:5>1<2>3<EOR>";

        var document = AdifReader.Read(text);

        var record = Assert.Single(document.Records);
        Assert.Equal("1<2>3", record.Get("COMMENT"));
        Assert.Equal("K1ABC", record.Get("CALL"));
    }

    [Fact]
    public void ParsesHeaderlessFile()
    {
        const string text = "<CALL:5>K1ABC<QSO_DATE:8>20260101<TIME_ON:6>120000<BAND:3>20m<MODE:3>FT8<EOR>";

        var document = AdifReader.Read(text);

        Assert.Single(document.Records);
        Assert.Empty(document.Header.Fields);
    }

    [Fact]
    public void TruncatedFieldProducesWarningButKeepsValue()
    {
        const string text = "<CALL:5>K1ABC<COMMENT:100>short<EOR>";

        var document = AdifReader.Read(text);

        Assert.Single(document.Records);
        Assert.Equal("short", document.Records[0].Get("COMMENT"));
        Assert.NotEmpty(document.Warnings);
    }

    [Fact]
    public void WriterRoundTripsQsoAndPreservesExtraFields()
    {
        var qso = new Qso
        {
            Callsign = "K1ABC",
            QsoDateUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            QsoDateOffUtc = new DateTime(2026, 1, 2, 3, 6, 7, DateTimeKind.Utc),
            Band = "20m",
            FrequencyMhz = 14.074,
            Mode = "FT8",
            RstSent = "-10",
            RstReceived = "-12",
            Name = "Jörg",
            GridSquare = "FN42",
            Country = "United States",
            MyCallsign = "W1AW",
            MyGridSquare = "FN31",
            LotwQslSent = "Y",
            LotwQslSentDate = new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc),
            LotwQslReceived = "Y",
            LotwQslReceivedDate = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
            ExtraFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["APP_HAMLOG_TEST"] = "custom ✓",
            },
        };

        var text = AdifWriter.ToText([qso]);
        Assert.Contains("<NAME:4>Jörg", text);
        Assert.Contains("<STATION_CALLSIGN:4>W1AW", text);
        Assert.Contains("<MY_GRIDSQUARE:4>FN31", text);
        Assert.DoesNotContain("MY_CALLSIGN", text);
        Assert.Contains("<APP_HAMLOG_TEST:", text);

        var document = AdifReader.Read(text);
        var record = Assert.Single(document.Records);
        var warnings = new List<string>();
        var parsed = AdifMapper.ToQso(record, new QsoDefaults("W1AW", "FN31", "W1AW"), QsoSource.Adif, warnings);

        Assert.NotNull(parsed);
        Assert.Equal(qso.Callsign, parsed.Callsign);
        Assert.Equal(qso.QsoDateUtc, parsed.QsoDateUtc);
        Assert.Equal(qso.QsoDateOffUtc, parsed.QsoDateOffUtc);
        Assert.Equal(qso.Band, parsed.Band);
        Assert.Equal(qso.FrequencyMhz!.Value, parsed.FrequencyMhz!.Value, 6);
        Assert.Equal(qso.Mode, parsed.Mode);
        Assert.Equal("Jörg", parsed.Name);
        Assert.Equal("W1AW", parsed.MyCallsign);
        Assert.Equal("FN31", parsed.MyGridSquare);
        Assert.Equal("custom ✓", parsed.ExtraFields["APP_HAMLOG_TEST"]);
        Assert.Equal("Y", parsed.LotwQslSent);
        Assert.Equal(qso.LotwQslReceivedDate, parsed.LotwQslReceivedDate);
        Assert.Empty(warnings);
    }

    [Fact]
    public void MapsLoTWConfirmationFieldsAndFrequencyInHz()
    {
        var record = new AdifRecord();
        record.Set("CALL", "DL1ABC");
        record.Set("QSO_DATE", "2026-03-04".Replace("-", string.Empty));
        record.Set("TIME_ON", "1830");
        record.Set("FREQ", "14074000");
        record.Set("MODE", "FT8");
        record.Set("LOTW_QSL_RCVD", "Y");
        record.Set("LOTW_QSLRDATE", "20260310");
        record.Set("COUNTRY", "Germany");

        var warnings = new List<string>();
        var qso = AdifMapper.ToQso(record, new QsoDefaults(), QsoSource.Lotw, warnings);

        Assert.NotNull(qso);
        Assert.Equal("20m", qso.Band);
        Assert.Equal(14.074, qso.FrequencyMhz!.Value, 6);
        Assert.Equal(new DateTime(2026, 3, 4, 18, 30, 0, DateTimeKind.Utc), qso.QsoDateUtc);
        Assert.Equal("Y", qso.LotwQslReceived);
        Assert.Equal(new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc), qso.LotwQslReceivedDate);
        Assert.Empty(warnings);
    }

    [Fact]
    public void PaperQslDatesSurviveRoundTripAndAreNotLotwDates()
    {
        var record = new AdifRecord();
        record.Set("CALL", "K1ABC");
        record.Set("QSO_DATE", "20260304");
        record.Set("TIME_ON", "1830");
        record.Set("BAND", "20m");
        record.Set("MODE", "CW");
        record.Set("QSLSDATE", "20260401");
        record.Set("QSLRDATE", "20260415");

        var qso = AdifMapper.ToQso(record, new QsoDefaults(), QsoSource.Adif, []);

        Assert.Null(qso!.LotwQslSentDate);
        Assert.Null(qso.LotwQslReceivedDate);
        var text = AdifWriter.ToText([qso]);
        Assert.Contains("<QSLSDATE:8>20260401", text);
        Assert.Contains("<QSLRDATE:8>20260415", text);
        Assert.DoesNotContain("LOTW_QSL", text);
    }

    [Fact]
    public void LotwReportQslDateIsALotwDate()
    {
        var record = new AdifRecord();
        record.Set("CALL", "K1ABC");
        record.Set("QSO_DATE", "20260304");
        record.Set("TIME_ON", "1830");
        record.Set("QSLRDATE", "20260415");

        var qso = AdifMapper.ToQso(record, new QsoDefaults(), QsoSource.Lotw, []);

        Assert.Equal(new DateTime(2026, 4, 15, 0, 0, 0, DateTimeKind.Utc), qso!.LotwQslReceivedDate);
        Assert.Empty(qso.ExtraFields);
    }

    [Fact]
    public void KeepsMicrowaveFrequenciesInMhz()
    {
        var record = new AdifRecord();
        record.Set("CALL", "K1ABC");
        record.Set("QSO_DATE", "20260304");
        record.Set("TIME_ON", "1830");
        record.Set("FREQ", "1296.2");
        record.Set("MODE", "CW");

        var warnings = new List<string>();
        var qso = AdifMapper.ToQso(record, new QsoDefaults(), QsoSource.Adif, warnings);

        Assert.NotNull(qso);
        Assert.Equal(1296.2, qso.FrequencyMhz!.Value, 6);
        Assert.Equal("23cm", qso.Band);
    }

    [Theory]
    [InlineData(14.074, "20m")]
    [InlineData(50.313, "6m")]
    [InlineData(144.2, "2m")]
    [InlineData(446.0, "70cm")]
    [InlineData(7.074, "40m")]
    [InlineData(28.074, "10m")]
    public void DerivesBandFromFrequency(double mhz, string expected)
    {
        Assert.Equal(expected, BandPlanner.FromFrequency(mhz));
    }

    [Theory]
    [InlineData("20M", "20m")]
    [InlineData("70CM", "70cm")]
    [InlineData("2m", "2m")]
    [InlineData("33CM", "33cm")]
    public void NormalizesBand(string input, string expected)
    {
        Assert.Equal(expected, BandPlanner.Normalize(input));
    }

    [Theory]
    [InlineData("SSB", "USB", true)]
    [InlineData("CW", "CW", true)]
    [InlineData("FT8", "FT4", false)]
    [InlineData("RTTY", "FSK", true)]
    [InlineData("AM", "FM", true)]
    public void ComparesModeFamilies(string left, string right, bool expected)
    {
        Assert.Equal(expected, ModeUtil.ModesMatch(left, null, right, null));
    }

    [Fact]
    public void ComparesSubmodeAgainstMode()
    {
        Assert.True(ModeUtil.ModesMatch("MFSK", "FT8", "FT8", null));
        Assert.True(ModeUtil.ModesMatch("FT8", null, "MFSK", "FT8"));
        Assert.False(ModeUtil.ModesMatch("MFSK", "FT4", "FT8", null));
    }

    [Fact]
    public void ConvertsQtJulianDateTime()
    {
        var ok = DateTimeUtil.TryFromJulianDay(2451545, 43_200_000, out var utc);

        Assert.True(ok);
        Assert.Equal(new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc), utc);
    }

    [Fact]
    public void MapsStationCallsignPerAdifAndLotwPrecedenceWithoutOverwritingWithDefaults()
    {
        var defaults = new QsoDefaults("W1AW", "FN31", "W1AW", 99);
        var warnings = new List<string>();

        // Explicit STATION_CALLSIGN for a previous callsign does not inherit current default grid/profileId.
        var rec1 = new AdifRecord();
        rec1.Set("CALL", "DL1ABC");
        rec1.Set("QSO_DATE", "20220501");
        rec1.Set("TIME_ON", "120000");
        rec1.Set("BAND", "20m");
        rec1.Set("MODE", "CW");
        rec1.Set("STATION_CALLSIGN", "N1OLD");

        var qso1 = AdifMapper.ToQso(rec1, defaults, QsoSource.Lotw, warnings);
        Assert.NotNull(qso1);
        Assert.Equal("N1OLD", qso1.MyCallsign);
        Assert.Equal("N1OLD", qso1.Operator);
        Assert.Null(qso1.MyGridSquare);
        Assert.Null(qso1.StationProfileId);

        // Deprecated APP_LoTW_OWNCALL is recognized when STATION_CALLSIGN is absent.
        var rec2 = new AdifRecord();
        rec2.Set("CALL", "K1ABC");
        rec2.Set("QSO_DATE", "20210501");
        rec2.Set("TIME_ON", "120000");
        rec2.Set("BAND", "40m");
        rec2.Set("MODE", "FT8");
        rec2.Set("APP_LoTW_OWNCALL", "KC1OLD");

        var qso2 = AdifMapper.ToQso(rec2, defaults, QsoSource.Lotw, warnings);
        Assert.NotNull(qso2);
        Assert.Equal("KC1OLD", qso2.MyCallsign);
        Assert.False(qso2.ExtraFields.ContainsKey("APP_LoTW_OWNCALL"));

        // Per ADIF 2.1.5+, OPERATOR is used as STATION_CALLSIGN when STATION_CALLSIGN is absent.
        var rec3 = new AdifRecord();
        rec3.Set("CALL", "G3ABC");
        rec3.Set("QSO_DATE", "20200501");
        rec3.Set("TIME_ON", "120000");
        rec3.Set("BAND", "20m");
        rec3.Set("MODE", "SSB");
        rec3.Set("OPERATOR", "N1OLD");

        var qso3 = AdifMapper.ToQso(rec3, defaults, QsoSource.Adif, warnings);
        Assert.NotNull(qso3);
        Assert.Equal("N1OLD", qso3.MyCallsign);
        Assert.Equal("N1OLD", qso3.Operator);
    }

    [Fact]
    public void WriterOmitsNonCallsignOperatorForAdifLotwConformance()
    {
        var qso = new Qso
        {
            Callsign = "K1ABC",
            QsoDateUtc = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc),
            Band = "20m",
            Mode = "CW",
            MyCallsign = "W1AW",
            Operator = "John Doe", // free text is not a valid ADIF OPERATOR callsign
        };

        var adif = AdifWriter.ToText([qso]);
        Assert.Contains("<STATION_CALLSIGN:4>W1AW", adif);
        Assert.DoesNotContain("<OPERATOR:", adif);
    }
}
