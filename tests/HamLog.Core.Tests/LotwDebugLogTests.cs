using System.IO.Compression;
using System.Net;
using System.Text;
using HamLog.Core.Lotw;

namespace HamLog.Core.Tests;

public class LotwDebugLogTests : IDisposable
{
    private const string Password = "p@ss word&1";
    private readonly string _directory = Directory.CreateTempSubdirectory("hamlog-debug").FullName;

    private string LogPath => Path.Combine(_directory, LotwDebugLog.FileName);

    private sealed class EchoHandler : HttpMessageHandler
    {
        public byte[]? Uploaded { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Content is not null) Uploaded = await request.Content.ReadAsByteArrayAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<!-- .UPL. accepted --> report <EOH>"),
            };
        }
    }

    [Fact]
    public async Task Upload_and_download_are_appended_without_the_password()
    {
        var tq8 = Path.Combine(_directory, "log.tq8");
        using (var gzip = new GZipStream(File.Create(tq8), CompressionMode.Compress))
        {
            gzip.Write(Encoding.UTF8.GetBytes("<Rec_Type:8>tCONTACT"));
        }

        var handler = new EchoHandler();
        using var http = new HttpClient(handler);
        using var client = new HttpLotwClient(http, new LotwDebugLog(LogPath, () => true));

        await client.UploadAsync("K1ABC", Password, tq8);
        var sentBytes = handler.Uploaded!;
        await client.DownloadReportAsync("K1ABC", Password, DateTime.UtcNow);

        var log = File.ReadAllText(LogPath);
        Assert.Contains("POST " + HttpLotwClient.UploadUrl, log);
        Assert.Contains("<Rec_Type:8>tCONTACT", log);
        Assert.Contains("GET " + HttpLotwClient.ReportUrl, log);
        Assert.Contains("<!-- .UPL. accepted -->", log);
        Assert.Contains("Authorization: [redacted]", log);
        Assert.Contains("password=[redacted]", log);
        Assert.DoesNotContain(Password, log);
        Assert.DoesNotContain(Uri.EscapeDataString(Password), log);
        // Logging must not consume the file before it is sent.
        Assert.True(sentBytes.AsSpan().IndexOf(File.ReadAllBytes(tq8)) >= 0);
    }

    [Fact]
    public async Task Nothing_is_written_while_the_switch_is_off()
    {
        using var http = new HttpClient(new EchoHandler());
        using var client = new HttpLotwClient(http, new LotwDebugLog(LogPath, () => false));

        await client.DownloadReportAsync("K1ABC", Password, DateTime.UtcNow);

        Assert.False(File.Exists(LogPath));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
