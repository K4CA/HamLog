using HamLog.Core.Data;
using Microsoft.Data.Sqlite;

namespace HamLog.Core.Tests;

public sealed class TestDatabase : IDisposable
{
    public TestDatabase()
    {
        Directory = Path.Combine(Path.GetTempPath(), "HamLogTests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(Directory);
        Database = new LogbookDatabase(Path.Combine(Directory, "test.db"));
        Database.Initialize();
        Repository = new LogbookRepository(Database);
        Profiles = new StationProfileRepository(Database);
    }

    public string Directory { get; }

    public LogbookDatabase Database { get; }

    public LogbookRepository Repository { get; }

    public StationProfileRepository Profiles { get; }

    public string FilePath => Path.Combine(Directory, "test.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
