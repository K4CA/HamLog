namespace HamLog.App.ViewModels;

public enum ActivityLevel
{
    Info,
    Success,
    Warning,
    Error,
}

public sealed record ActivityLine(DateTime TimestampUtc, ActivityLevel Level, string Message)
{
    public string TimeText => TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
}

public sealed record PeriodOption(string Label, int Days)
{
    public override string ToString() => Label;
}
