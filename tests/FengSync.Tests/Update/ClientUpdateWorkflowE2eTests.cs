using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using FengSync.Core.Updates;

namespace FengSync.Tests;

/// <summary>
/// Client-side release hand-off tests. They never contact GitHub, start WPF, or
/// use a real profile/settings directory: the HTTP transport and installer launch
/// are both fakes and every file is below a random temporary layout.
/// </summary>
public sealed class ClientUpdateWorkflowE2eTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FengSync-client-update-tests", Guid.NewGuid().ToString("N"));
    public ClientUpdateWorkflowE2eTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task Fake_release_downloads_setup_and_hands_off_with_exact_silent_installer_arguments()
    {
        var layout = await CreateLayoutAsync();
        var installer = "new setup bytes"u8.ToArray();
        var launches = new List<ProcessStartInfo>();
        var handoff = await CreateWorkflow(installer, launches).DownloadValidateAndLaunchAsync(Release(installer), layout.Executable, layout.Installation, "1.0.0");

        Assert.Equal(layout.Installation, handoff.InstallationDirectory);
        Assert.True(File.Exists(handoff.InstallerPath));
        Assert.StartsWith(Path.Combine(Path.GetTempPath(), "FengSync", "updates"), handoff.TaskDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.Single(launches);
        var start = launches[0];
        Assert.Equal(handoff.InstallerPath, start.FileName);
        var args = start.ArgumentList.ToArray();
        Assert.Contains("/VERYSILENT", args); Assert.Contains("/SUPPRESSMSGBOXES", args); Assert.Contains("/NORESTART", args); Assert.Contains("/SP-", args);
        Assert.Contains("/CLOSEAPPLICATIONS", args); Assert.Contains("/RELAUNCH=1", args); Assert.Contains("/DIR=" + layout.Installation, args); Assert.Contains("/UPDATEDFROM=1.0.0", args);
        Assert.Equal("old executable", await File.ReadAllTextAsync(layout.Executable));
        Assert.Equal("keep me", await File.ReadAllTextAsync(Path.Combine(layout.Installation, "my-notes.txt")));
        Assert.Equal("old profile", await File.ReadAllTextAsync(Path.Combine(layout.UserData, "profiles.json")));
        Directory.Delete(handoff.TaskDirectory, true);
    }

    [Fact]
    public async Task Bad_hash_is_rejected_before_installer_launch()
    {
        var layout = await CreateLayoutAsync(); var installer = "new setup bytes"u8.ToArray();
        var launches = new List<ProcessStartInfo>();
        var workflow = new UpdateInstallWorkflow(new HttpClient(new ReleaseHandler(installer, new string('0', 64))), start => { launches.Add(start); return new Process(); });

        await Assert.ThrowsAsync<InvalidDataException>(() => workflow.DownloadValidateAndLaunchAsync(Release(installer), layout.Executable, layout.Installation, "1.0.0"));
        Assert.Empty(launches);
        Assert.Equal("old executable", await File.ReadAllTextAsync(layout.Executable));
    }

    [Fact]
    public async Task Installer_start_failure_never_exits_or_modifies_installation()
    {
        var layout = await CreateLayoutAsync(); var installer = "new setup bytes"u8.ToArray();
        string? failedTaskDirectory = null;
        var startFailure = new UpdateInstallWorkflow(new HttpClient(new ReleaseHandler(installer)), start =>
        {
            failedTaskDirectory = start.WorkingDirectory;
            return null;
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => startFailure.DownloadValidateAndLaunchAsync(Release(installer), layout.Executable, layout.Installation, "1.0.0"));
        Assert.NotNull(failedTaskDirectory);
        Assert.False(Directory.Exists(failedTaskDirectory));
        Assert.Equal("old executable", await File.ReadAllTextAsync(layout.Executable));
        Assert.Equal("keep me", await File.ReadAllTextAsync(Path.Combine(layout.Installation, "my-notes.txt")));
    }

    [Fact]
    public async Task Unsafe_or_unavailable_installation_is_rejected_without_any_http_request()
    {
        var layout = await CreateLayoutAsync(); var calls = 0;
        var workflow = new UpdateInstallWorkflow(new HttpClient(new DelegateHandler(_ => { calls++; throw new InvalidOperationException("HTTP must not run"); })));
        await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.DownloadValidateAndLaunchAsync(Release(Array.Empty<byte>()), layout.Executable, Path.Combine(_root, "different-base"), "1.0.0"));
        Assert.Equal(0, calls);

        var unavailable = Path.Combine(_root, "missing", "FengSync.exe");
        await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.DownloadValidateAndLaunchAsync(Release(Array.Empty<byte>()), unavailable, Path.GetDirectoryName(unavailable)!, "1.0.0"));
        Assert.Equal(0, calls);
    }

    private UpdateInstallWorkflow CreateWorkflow(byte[] installer, List<ProcessStartInfo> launches) => new(new HttpClient(new ReleaseHandler(installer)), start => { launches.Add(start); return new Process(); });
    private static GitHubReleaseInfo Release(byte[] installer) => new("test", "v2.0.0", "", new Uri("https://github.com/example/release"), new Uri("https://example.test/FengSync-2.0.0-win-x64-Setup.exe"), new Uri("https://example.test/FengSync-2.0.0-win-x64-Setup.exe.sha256"), installer.Length, null);

    private async Task<Layout> CreateLayoutAsync()
    {
        var installation = Path.Combine(_root, Guid.NewGuid().ToString("N"), "install"); var userData = Path.Combine(_root, Guid.NewGuid().ToString("N"), "user-data");
        Directory.CreateDirectory(installation); Directory.CreateDirectory(userData);
        var executable = Path.Combine(installation, "FengSync.exe"); await File.WriteAllTextAsync(executable, "old executable"); await File.WriteAllTextAsync(Path.Combine(installation, "my-notes.txt"), "keep me"); await File.WriteAllTextAsync(Path.Combine(userData, "profiles.json"), "old profile");
        return new(installation, userData, executable);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    private sealed record Layout(string Installation, string UserData, string Executable);
    private sealed class ReleaseHandler(byte[] installer, string? checksum = null) : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) { var content = request.RequestUri!.AbsolutePath.EndsWith("sha256", StringComparison.Ordinal) ? new StringContent((checksum ?? Convert.ToHexString(SHA256.HashData(installer)).ToLowerInvariant()) + "  FengSync-Setup.exe") : new ByteArrayContent(installer); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content }); } }
    private sealed class DelegateHandler(Action<HttpRequestMessage> action) : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) { action(request); throw new UnreachableException(); } }
}
