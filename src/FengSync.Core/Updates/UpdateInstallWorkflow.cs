using System.Diagnostics;

namespace FengSync.Core.Updates;

/// <summary>
/// Performs the client-side half of an update: verify the running installation,
/// download and verify the signed-release Setup executable, then start it in
/// silent per-user upgrade mode. The installer replaces files and relaunches FengSync.
/// </summary>
public sealed class UpdateInstallWorkflow
{
    private readonly HttpClient _http;
    private readonly Func<ProcessStartInfo, Process?> _startProcess;

    public UpdateInstallWorkflow(HttpClient http, Func<ProcessStartInfo, Process?>? startProcess = null)
    {
        _http = http;
        _startProcess = startProcess ?? Process.Start;
    }

    public async Task<UpdateInstallHandoff> DownloadValidateAndLaunchAsync(
        GitHubReleaseInfo release, string executable, string baseDirectory, string currentVersion,
        IProgress<UpdateDownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!InstallationSafety.TryValidate(executable, baseDirectory, out var installation, out var safety))
            throw new InvalidOperationException(safety ?? "安装目录验证失败。");

        var downloaded = await new UpdateInstallerDownloader(_http).DownloadAsync(release.InstallerUrl, release.Sha256Url, progress, cancellationToken);
        try
        {
            var start = new ProcessStartInfo(downloaded.InstallerPath) { UseShellExecute = false, WorkingDirectory = downloaded.TaskDirectory };
            foreach (var argument in new[]
            {
                "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/CLOSEAPPLICATIONS",
                "/DIR=" + installation, "/RELAUNCH=1", "/UPDATEDFROM=" + currentVersion
            }) start.ArgumentList.Add(argument);
            if (_startProcess(start) is null) throw new InvalidOperationException("无法启动更新安装程序。");
            return new(downloaded.TaskDirectory, installation, downloaded.InstallerPath);
        }
        catch
        {
            // No failed hand-off artifact is reusable: remove the downloaded Setup and checksum.
            try { Directory.Delete(downloaded.TaskDirectory, recursive: true); } catch { }
            throw;
        }
    }
}

public sealed record UpdateInstallHandoff(string TaskDirectory, string InstallationDirectory, string InstallerPath);
