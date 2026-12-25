using System.IO;

namespace HamLog.App.Infrastructure;

public static class AppPaths
{
    static AppPaths()
    {
        var overrideDirectory = Environment.GetEnvironmentVariable("HAMLOG_DATA_DIR");
        DataDirectory = string.IsNullOrWhiteSpace(overrideDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HamLog")
            : Path.GetFullPath(overrideDirectory);

        LogsDirectory = Path.Combine(DataDirectory, "logs");
        LotwDirectory = Path.Combine(DataDirectory, "lotw");
        BackupsDirectory = Path.Combine(DataDirectory, "backups");
        DatabasePath = Path.Combine(DataDirectory, "hamlog.db");
        DemoDatabasePath = Path.Combine(DataDirectory, "demo.db");

        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(LotwDirectory);
        Directory.CreateDirectory(BackupsDirectory);
    }

    public static string DataDirectory { get; }

    public static string DatabasePath { get; }

    public static string DemoDatabasePath { get; }

    public static string LogsDirectory { get; }

    public static string LotwDirectory { get; }

    public static string BackupsDirectory { get; }

    /// <summary>LOTWData.txt lives in the folder that holds the executable.</summary>
    public static string LotwDebugFilePath =>
        Path.Combine(AppContext.BaseDirectory, HamLog.Core.Lotw.LotwDebugLog.FileName);

    public static string LogFilePath => Path.Combine(LogsDirectory, $"hamlog-{DateTime.Now:yyyyMMdd}.log");
}

public sealed class FileLogger : HamLog.Core.Logging.IAppLogger
{
    private readonly object _gate = new();
    private readonly string _path;

    public FileLogger(string? path = null)
    {
        _path = path ?? AppPaths.LogFilePath;
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
    }

    public string FilePath => _path;

    public void Info(string message) => Write("INFO", message, null);

    public void Warn(string message) => Write("WARN", message, null);

    public void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    private void Write(string level, string message, Exception? exception)
    {
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
            if (exception is not null)
            {
                line += Environment.NewLine + exception;
            }

            lock (_gate)
            {
                File.AppendAllText(_path, line + Environment.NewLine);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
