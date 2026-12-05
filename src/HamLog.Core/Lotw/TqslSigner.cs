using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace HamLog.Core.Lotw;

/// <summary>Signs an ADIF export with TrustedQSL (TQSL), producing the .tq8 file LoTW accepts.</summary>
public sealed partial class TqslSigner : ITqslSigner
{
    private readonly TimeSpan _timeout;

    [GeneratedRegex(@"Final Status:\s*(?<desc>.+?)\s*\((?<code>\d+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex FinalStatusRegex();

    public TqslSigner(TimeSpan? timeout = null)
    {
        _timeout = timeout ?? TimeSpan.FromMinutes(3);
    }

    public async Task<TqslSignResult> SignAsync(TqslSignRequest request, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(request.InputAdifPath))
        {
            return new TqslSignResult(false, $"ADIF export not found: {request.InputAdifPath}");
        }

        var executable = ResolveTqslPath(request.TqslPath);
        if (executable is null)
        {
            return new TqslSignResult(
                false,
                "TQSL was not found. Install TrustedQSL from arrl.org/lotw and set the TQSL path on the LoTW page.");
        }

        var outputDirectory = Path.GetDirectoryName(Path.GetFullPath(request.OutputTq8Path));
        if (!string.IsNullOrEmpty(outputDirectory)) Directory.CreateDirectory(outputDirectory);
        if (File.Exists(request.OutputTq8Path)) File.Delete(request.OutputTq8Path);

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(request.InputAdifPath)) ?? Environment.CurrentDirectory,
        };

        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(request.Callsign.Trim().ToUpperInvariant());

        if (!string.IsNullOrWhiteSpace(request.StationLocation))
        {
            startInfo.ArgumentList.Add("-l");
            startInfo.ArgumentList.Add(request.StationLocation.Trim());
        }

        // Batch mode, no date-range dialog, and do not let MY_* fields in the ADIF override
        // the chosen station location. Use -a all when intentionally resubmitting/updating LoTW QSOs.
        startInfo.ArgumentList.Add("-d");
        startInfo.ArgumentList.Add("-a");
        startInfo.ArgumentList.Add(request.AllowDuplicates ? "all" : "compliant");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add("ignore");
        startInfo.ArgumentList.Add("-o");
        startInfo.ArgumentList.Add(Path.GetFullPath(request.OutputTq8Path));
        startInfo.ArgumentList.Add(Path.GetFullPath(request.InputAdifPath));
        startInfo.ArgumentList.Add("-x");

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null) stdout.AppendLine(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null) stderr.AppendLine(e.Data);
        };

        try
        {
            if (!process.Start()) return new TqslSignResult(false, "TQSL could not be started.");

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_timeout);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                TryKill(process);
                return new TqslSignResult(
                    false,
                    $"TQSL did not finish within {_timeout.TotalMinutes:0} minutes. If your certificate has a passphrase, " +
                    "TQSL may be waiting for it.",
                    executable);
            }

            // Make sure the asynchronous output readers have drained.
            process.WaitForExit(2000);

            var details = JoinOutput(stdout, stderr);
            var finalStatusCode = ParseFinalStatusCode(details);
            var outputExists = File.Exists(request.OutputTq8Path) &&
                               new FileInfo(request.OutputTq8Path).Length > 0;

            // TQSL may return a non-zero exit code (for example code 9) when it skips duplicates or
            // out-of-date-range QSOs but still writes a valid signed file. The output file is the source of truth.
            if (!outputExists)
            {
                var failureMessage = finalStatusCode == 8
                    ? "TQSL skipped all QSOs because they are duplicates or outside the callsign certificate's date range. " +
                      "Enable 'Resubmit already-uploaded QSOs' if you are updating existing LoTW records."
                    : process.ExitCode != 0
                        ? string.IsNullOrWhiteSpace(details)
                            ? $"TQSL exited with code {process.ExitCode}."
                            : $"TQSL failed: {details}"
                        : "TQSL produced no .tq8 file.";

                return new TqslSignResult(
                    false,
                    failureMessage,
                    executable,
                    FinalStatusCode: finalStatusCode);
            }

            return new TqslSignResult(
                true,
                string.IsNullOrWhiteSpace(details) ? "Log signed with TQSL." : $"Log signed with TQSL. {details}",
                executable,
                request.OutputTq8Path,
                finalStatusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw;
        }
        catch (Exception ex)
        {
            TryKill(process);
            return new TqslSignResult(false, $"Could not run TQSL: {ex.Message}", executable);
        }
    }

    /// <summary>Finds tqsl.exe in an explicit path, the standard install folders, or PATH.</summary>
    public static string? ResolveTqslPath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var path = Environment.ExpandEnvironmentVariables(configuredPath.Trim().Trim('"'));
            if (Directory.Exists(path))
            {
                var inDirectory = Path.Combine(path, "tqsl.exe");
                if (File.Exists(inDirectory)) return inDirectory;
            }

            if (File.Exists(path)) return path;
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        foreach (var root in new[] { programFiles, programFilesX86 })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var candidate = Path.Combine(root, "TrustedQSL", "tqsl.exe");
            if (File.Exists(candidate)) return candidate;
        }

        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathVariable))
        {
            foreach (var directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var candidate = Path.Combine(directory.Trim(), "tqsl.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException)
                {
                    // Ignore malformed PATH entries.
                }
            }
        }

        return null;
    }

    private static int? ParseFinalStatusCode(string details)
    {
        if (string.IsNullOrWhiteSpace(details)) return null;
        var matches = FinalStatusRegex().Matches(details);
        if (matches.Count == 0) return null;

        var last = matches[^1].Groups["code"].Value;
        return int.TryParse(last, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) ? code : null;
    }

    private static string JoinOutput(StringBuilder stdout, StringBuilder stderr)
    {
        var text = (stdout.ToString().Trim() + Environment.NewLine + stderr.ToString().Trim()).Trim();
        if (text.Length > 1500) text = text[^1500..];
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }
}
