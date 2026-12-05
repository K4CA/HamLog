using System.IO;
using System.Windows;
using System.Windows.Threading;
using HamLog.App.Infrastructure;
using HamLog.App.Services;
using HamLog.App.Views;
using HamLog.Core.Data;

namespace HamLog.App;

public partial class App : Application
{
    private AppHost? _host;
    private FileLogger? _logger;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _logger = new FileLogger();
        var logger = _logger;
        logger.Info("Application starting.");

        CommandErrors.Handler = ShowUnexpectedError;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            logger.Error("Unhandled application exception.", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            logger.Error("Unobserved task exception.", args.Exception);
            args.SetObserved();
        };

        if (e.Args.Any(arg => arg.Equals("--init-db", StringComparison.OrdinalIgnoreCase)))
        {
            var exitCode = InitializeDatabaseOnly(e.Args, logger);
            Shutdown(exitCode);
            return;
        }

        if (e.Args.Any(arg => arg.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            var exitCode = await SelfTestRunner.RunAsync(e.Args, logger).ConfigureAwait(true);
            Shutdown(exitCode);
            return;
        }

        try
        {
            var demo = e.Args.Any(arg => arg.Equals("--demo", StringComparison.OrdinalIgnoreCase));
            _host = await AppHost.CreateAsync(new AppHostOptions { DemoMode = demo }).ConfigureAwait(true);

            var window = new MainWindow(_host.Main);
            MainWindow = window;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            window.Show();

            await _host.Main.InitializeAsync().ConfigureAwait(true);
            logger.Info("Main window shown.");
        }
        catch (Exception ex)
        {
            logger.Error("HamLog could not start.", ex);
            MessageBox.Show(
                $"HamLog could not start.\n\n{ex.Message}\n\nSee the log at:\n{logger.FilePath}",
                "HamLog",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (_host is not null)
            {
                _host.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        catch (Exception ex)
        {
            _logger?.Warn($"Error during shutdown: {ex.Message}");
        }

        base.OnExit(e);
    }

    private static int InitializeDatabaseOnly(string[] args, FileLogger logger)
    {
        try
        {
            var dbIndex = Array.FindIndex(args, a => a.Equals("--db", StringComparison.OrdinalIgnoreCase));
            var dbPath = dbIndex >= 0 && dbIndex + 1 < args.Length
                ? Path.GetFullPath(args[dbIndex + 1])
                : AppPaths.DatabasePath;

            var database = new LogbookDatabase(dbPath);
            database.Initialize();
            logger.Info($"Database initialized at '{database.DatabasePath}'.");
            return 0;
        }
        catch (Exception ex)
        {
            logger.Error("Database initialization failed.", ex);
            return 1;
        }
    }

    private void ShowUnexpectedError(Exception exception)
    {
        _logger?.Error("Unexpected command error.", exception);

        try
        {
            if (MainWindow is { IsVisible: true })
            {
                MessageDialog.ShowError(MainWindow, "Something went wrong", exception.Message);
            }
            else
            {
                MessageBox.Show(exception.Message, "HamLog", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger?.Error("Unhandled UI exception.", e.Exception);
        ShowUnexpectedError(e.Exception);
        e.Handled = true;
    }
}
