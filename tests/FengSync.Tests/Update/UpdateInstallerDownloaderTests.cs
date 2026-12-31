using System.Net;
using System.Security.Cryptography;
using FengSync.Core.Updates;

namespace FengSync.Tests;

public sealed class UpdateInstallerDownloaderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FengSync-tests", Guid.NewGuid().ToString("N"));
    public UpdateInstallerDownloaderTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task Downloader_uses_fake_http_and_rejects_bad_checksum()
    {
        var bytes = new byte[] { 1, 2, 3 }; var h = new FakeHandler(bytes, new string('0', 64));
        await Assert.ThrowsAsync<InvalidDataException>(() => new UpdateInstallerDownloader(new HttpClient(h)).DownloadAsync(new("https://example.test/FengSync-Setup.exe"), new("https://example.test/FengSync-Setup.exe.sha256")));
    }

    [Fact]
    public async Task Downloader_downloads_bytes_reports_progress_and_accepts_matching_sha256()
    {
        var bytes = "setup installer bytes"u8.ToArray(); var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var progress = new List<UpdateDownloadProgress>();
        var package = await new UpdateInstallerDownloader(new HttpClient(new DownloadHandler(bytes, hash))).DownloadAsync(new("https://example.test/FengSync-Setup.exe"), new("https://example.test/FengSync-Setup.exe.sha256"), new InlineProgress(progress));
        try { Assert.Equal(bytes, await File.ReadAllBytesAsync(package.InstallerPath)); Assert.Equal(hash, UpdateInstallerDownloader.ParseChecksum(await File.ReadAllTextAsync(package.Sha256Path))); Assert.NotEmpty(progress); }
        finally { Directory.Delete(package.TaskDirectory, true); }
    }

    [Fact]
    public async Task Downloader_honors_cancellation_and_rejects_declared_or_streamed_size_over_limit()
    {
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new UpdateInstallerDownloader(new HttpClient(new DownloadHandler([1], new string('a', 64)))).DownloadAsync(new("https://example.test/FengSync-Setup.exe"), new("https://example.test/FengSync-Setup.exe.sha256"), cancellationToken: cancelled.Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => new UpdateInstallerDownloader(new HttpClient(new DownloadHandler([1], new string('a', 64), UpdateInstallerDownloader.MaximumInstallerBytes + 1))).DownloadAsync(new("https://example.test/FengSync-Setup.exe"), new("https://example.test/FengSync-Setup.exe.sha256")));
    }

    [Fact]
    public void Checksum_parser_accepts_standard_and_bare_hex_and_rejects_invalid_text()
    {
        Assert.Equal(new string('a', 64), UpdateInstallerDownloader.ParseChecksum(new string('A', 64) + "  FengSync-1.0.0-win-x64-Setup.exe\n"));
        Assert.Equal(new string('b', 64), UpdateInstallerDownloader.ParseChecksum(new string('b', 64)));
        Assert.Throws<InvalidDataException>(() => UpdateInstallerDownloader.ParseChecksum("not-a-checksum"));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    private sealed class FakeHandler(byte[] installer, string hash) : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("sha256") ? hash + "  FengSync-Setup.exe" : Convert.ToBase64String(installer)) }); }
    private sealed class DownloadHandler(byte[] bytes, string hash, long? declaredLength = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.RequestUri!.AbsolutePath.EndsWith("sha256")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(hash + "  FengSync-Setup.exe") });
            var content = new ByteArrayContent(bytes); if (declaredLength is not null) content.Headers.ContentLength = declaredLength;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
    private sealed class InlineProgress(List<UpdateDownloadProgress> values) : IProgress<UpdateDownloadProgress> { public void Report(UpdateDownloadProgress value) => values.Add(value); }
}
