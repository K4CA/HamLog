using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HamLog.App.Infrastructure;
using HamLog.App.Services;
using HamLog.App.Views;
using HamLog.Core.Models;

namespace HamLog.App.Services;

/// <summary>
/// Development smoke test. It boots the real window with demo data, visits every page, renders
/// screenshots and verifies that all XAML loads. Run with: HamLog.exe --selftest --screenshot &lt;dir&gt;
/// </summary>
public static class SelfTestRunner
{
    public static async Task<int> RunAsync(string[] args, FileLogger logger)
    {
        var screenshotIndex = Array.FindIndex(args, a => a.Equals("--screenshot", StringComparison.OrdinalIgnoreCase));
        var screenshotDirectory = screenshotIndex >= 0 && screenshotIndex + 1 < args.Length
            ? Path.GetFullPath(args[screenshotIndex + 1])
            : Path.Combine(Path.GetTempPath(), "HamLogSelfTest", DateTime.Now.ToString("yyyyMMdd-HHmmss"));

        var databaseDirectory = Path.Combine(Path.GetTempPath(), "HamLogSelfTest", "db-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(databaseDirectory);
        Directory.CreateDirectory(screenshotDirectory);

        var resultPath = Path.Combine(screenshotDirectory, "selftest.txt");
        AppHost? host = null;
        MainWindow? window = null;

        try
        {
            var protector = new DpapiSecretProtector();
            if (protector.Unprotect(protector.Protect("hamlog-dpapi-check")) != "hamlog-dpapi-check")
            {
                throw new InvalidOperationException("Windows DPAPI round-trip failed.");
            }

            logger.Info("DPAPI self-check passed.");

            host = await AppHost.CreateAsync(new AppHostOptions
            {
                DatabasePath = Path.Combine(databaseDirectory, "selftest.db"),
                DemoMode = true,
                AutoStartUdp = false,
            }).ConfigureAwait(true);

            window = new MainWindow(host.Main)
            {
                Width = 1500,
                Height = 940,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 40,
                Top = 40,
                ShowInTaskbar = false,
                ShowActivated = false,
            };

            window.Show();
            await host.Main.InitializeAsync().ConfigureAwait(true);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(500);

            await SendDemoUdpPacketsAsync(host).ConfigureAwait(true);

            var written = new List<string>();
            foreach (var nav in host.Main.NavItems)
            {
                host.Main.SelectedNav = nav;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await Task.Delay(350);
                window.UpdateLayout();

                var name = new string(nav.Title.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                var path = Path.Combine(screenshotDirectory, $"{name}.png");
                RenderWindow(window, path);
                written.Add(path);
                logger.Info($"Self-test rendered {path}");
            }

            // Also exercise the custom chrome at maximum and at the minimum supported size.
            host.Main.SelectedNav = host.Main.NavItems[0];
            host.Main.Logbook.SearchText = "zz-no-such-contact";
            await Task.Delay(900);
            window.UpdateLayout();

            var emptyPath = Path.Combine(screenshotDirectory, "empty-logbook.png");
            RenderWindow(window, emptyPath);
            written.Add(emptyPath);

            host.Main.Logbook.SearchText = string.Empty;
            await Task.Delay(700);

            window.WindowState = WindowState.Maximized;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(250);
            window.UpdateLayout();

            var maximizedPath = Path.Combine(screenshotDirectory, "maximized.png");
            RenderWindow(window, maximizedPath);
            written.Add(maximizedPath);

            window.WindowState = WindowState.Normal;
            window.Width = 1120;
            window.Height = 700;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(250);

            foreach (var nav in host.Main.NavItems)
            {
                host.Main.SelectedNav = nav;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await Task.Delay(250);
                window.UpdateLayout();

                var name = new string(nav.Title.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                var compactPath = Path.Combine(screenshotDirectory, $"compact-{name}.png");
                RenderWindow(window, compactPath);
                written.Add(compactPath);
            }

            host.Main.SelectedNav = host.Main.NavItems[0];
            window.Width = 1500;
            window.Height = 940;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(250);

            var editorQso = (await host.Repository
                    .QueryAsync(new LogbookQuery { Limit = 1, Ascending = true })
                    .ConfigureAwait(true))
                .FirstOrDefault();

            if (editorQso is not null)
            {
                var allProfiles = await host.Profiles.GetAllAsync().ConfigureAwait(true);
                var editor = new QsoEditorWindow(host.Settings.ToQsoDefaults(), editorQso, allProfiles)
                {
                    Owner = window,
                    ShowInTaskbar = false,
                };

                editor.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await Task.Delay(300);
                editor.UpdateLayout();

                var editorPath = Path.Combine(screenshotDirectory, "qsoeditor.png");
                RenderWindow(editor, editorPath);
                written.Add(editorPath);
                logger.Info($"Self-test rendered {editorPath}");
                editor.Close();
            }

            var messageDialog = new MessageDialog(
                "Delete contact",
                "Delete K1ABC — 2026-11-14 18:42 UTC · 20m FT8? This cannot be undone.",
                "Delete contact",
                "Cancel",
                dangerous: true)
            {
                Owner = window,
                ShowInTaskbar = false,
            };

            messageDialog.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(250);
            messageDialog.UpdateLayout();

            var dialogPath = Path.Combine(screenshotDirectory, "dialog.png");
            RenderWindow(messageDialog, dialogPath);
            written.Add(dialogPath);
            messageDialog.Close();

            // Live NOAA data; feeds that cannot be reached render as "No data" and do not fail the run.
            var spaceWx = new SpaceWX { Owner = window, ShowInTaskbar = false, ShowActivated = false };
            spaceWx.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            for (var i = 0; i < 100 && !spaceWx.RefreshButton.IsEnabled; i++)
            {
                await Task.Delay(250);
            }

            spaceWx.UpdateLayout();
            var spaceWxPath = Path.Combine(screenshotDirectory, "spacewx.png");
            RenderWindow(spaceWx, spaceWxPath);
            written.Add(spaceWxPath);

            spaceWx.Height = 1500;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var spaceWxFullPath = Path.Combine(screenshotDirectory, "spacewx-full.png");
            RenderWindow(spaceWx, spaceWxFullPath);
            written.Add(spaceWxFullPath);
            spaceWx.Close();

            await File.WriteAllLinesAsync(resultPath,
            [
                "HamLog self-test passed.",
                $"Screenshots: {screenshotDirectory}",
                $"QSOs: {await host.Repository.CountAsync()}",
                ..written.Select(p => "  " + Path.GetFileName(p)),
            ]);

            return 0;
        }
        catch (Exception ex)
        {
            logger.Error("Self-test failed.", ex);
            try
            {
                await File.WriteAllTextAsync(resultPath, "HamLog self-test FAILED.\n" + ex);
            }
            catch (IOException)
            {
            }

            return 1;
        }
        finally
        {
            try
            {
                window?.Close();
            }
            catch (InvalidOperationException)
            {
            }

            if (host is not null) await host.DisposeAsync().ConfigureAwait(true);

            try
            {
                Directory.Delete(databaseDirectory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static void RenderWindow(Window window, string path)
    {
        window.UpdateLayout();

        var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>Exercises the real UDP listener and ingest pipeline for the screenshot run.</summary>
    private static async Task SendDemoUdpPacketsAsync(AppHost host)
    {
        var port = 2237;
        if (!await TryStartListenerAsync(host, port))
        {
            using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
            if (!await TryStartListenerAsync(host, port))
            {
                return;
            }
        }

        using var sender = new UdpClient();
        var now = DateTime.UtcNow;
        await sender.SendAsync(StatusPacket(14_074_000, "FT8", "SM0TEST"), new IPEndPoint(IPAddress.Loopback, port));
        await sender.SendAsync(QsoLoggedPacket(now, "SM0TEST", "JO99"), new IPEndPoint(IPAddress.Loopback, port));
        await Task.Delay(700);
    }

    private static async Task<bool> TryStartListenerAsync(AppHost host, int port)
    {
        host.Main.Wsjtx.PortText = port.ToString();
        host.Main.Wsjtx.ToggleListeningCommand.Execute(null);

        for (var i = 0; i < 60 && !host.Main.Wsjtx.IsListening; i++)
        {
            await Task.Delay(50);
        }

        return host.Main.Wsjtx.IsListening;
    }

    private static byte[] QsoLoggedPacket(DateTime timeOffUtc, string dxCall, string dxGrid)
    {
        using var stream = new MemoryStream();
        WriteUInt32(stream, 0xADBCCBDA);
        WriteUInt32(stream, 2);
        WriteUInt32(stream, 5); // QSO_LOGGED
        WriteString(stream, "WSJT-X");

        var julianDay = 2_440_588L + (long)(timeOffUtc.Date - DateTime.UnixEpoch.Date).TotalDays;
        WriteUInt64(stream, (ulong)julianDay);
        WriteUInt32(stream, (uint)timeOffUtc.TimeOfDay.TotalMilliseconds);

        WriteString(stream, dxCall);
        WriteString(stream, dxGrid);
        WriteUInt64(stream, 14_074_000);
        WriteString(stream, "FT8");
        WriteString(stream, "-09");
        WriteString(stream, "-12");
        WriteString(stream, "50");
        WriteString(stream, "Self-test contact from the WSJT-X bridge.");
        WriteString(stream, "Test Operator");
        WriteString(stream, "W1AW");
        WriteString(stream, "W1AW");
        WriteString(stream, "FN31");
        WriteString(stream, string.Empty);
        WriteString(stream, string.Empty);

        return stream.ToArray();
    }

    private static byte[] StatusPacket(ulong dialFrequency, string mode, string dxCall)
    {
        using var stream = new MemoryStream();
        WriteUInt32(stream, 0xADBCCBDA);
        WriteUInt32(stream, 2);
        WriteUInt32(stream, 1); // Status
        WriteString(stream, "WSJT-X");
        WriteUInt64(stream, dialFrequency);
        WriteString(stream, mode);
        WriteString(stream, dxCall);
        WriteString(stream, "-12");
        WriteString(stream, mode);
        stream.WriteByte(0);
        stream.WriteByte(1);
        stream.WriteByte(0);
        return stream.ToArray();
    }

    private static void WriteString(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteUInt32(stream, (uint)bytes.Length);
        stream.Write(bytes);
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        stream.WriteByte((byte)(value >> 24));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    private static void WriteUInt64(Stream stream, ulong value)
    {
        WriteUInt32(stream, (uint)(value >> 32));
        WriteUInt32(stream, (uint)value);
    }
}
