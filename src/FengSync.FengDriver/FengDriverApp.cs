using System.Diagnostics;
using System.Windows;
using FengSync.Core.Configuration;
using FengSync.Core.Mount;
using FengSync.Core.Rclone.Lifecycle;
using FengSync.Localization;
using FengSync.Services;
using FengSync.Views;

namespace FengSync.FengDriver;

/// <summary>
/// Standalone FengDriver entry point: the cloud drive management window, packaged as its own executable
/// so the release folder and Start Menu offer one entry per main workflow. It installs its own
/// <see cref="IAppServiceHost"/>, so the shared windows never depend on the main shell's <c>App</c> type.
/// </summary>
public partial class FengDriverApp : Application, IAppServiceHost
{
    private readonly RcloneLifecycleHost _rcloneLifecycle = new();
    private readonly RcloneMountService _mountService;
    private readonly CloudTransferQueue _cloudTransfers = new(history: new CloudTransferHistoryRepository());
    private int _shutdownStarted;

    public FengDriverApp()
    {
        // FengDriver owns its own daemon, so it needs its own proxy hook: the main shell's App never runs
        // in this process, and without this the standalone entry would silently ignore the setting.
        _rcloneLifecycle.ProxyOptionsProvider = RcloneProxySettings.LoadAsync;
        // FengDriver owns its own daemon, so it needs its own record store: a mount started here is remembered
        // here, and this entry point has to be able to put its own mounts back without the main shell running.
        _mountService = new RcloneMountService(_rcloneLifecycle, records: new MountRecordStore());
        // Before OnStartup: the window reads AppServices.Current while its own constructor runs.
        AppServices.Install(this);
        // The window coordinates asynchronous cleanup before the dispatcher is torn down.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    public RcloneLifecycleHost RcloneHost => _rcloneLifecycle;
    public IRcloneLifecycleClient RcloneLifecycle => _rcloneLifecycle;
    public RcloneMountService MountService => _mountService;
    public CloudTransferQueue CloudTransfers => _cloudTransfers;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Same software-rendering fallback as the main shell; UI automation captures windows on a private desktop.
        System.Windows.Media.RenderOptions.ProcessRenderMode =
            Environment.GetEnvironmentVariable("FENGSYNC_FORCE_SOFTWARE_RENDERING") == "1"
                ? System.Windows.Interop.RenderMode.SoftwareOnly
                : System.Windows.Interop.RenderMode.Default;
        // Same two steps as the main shell, and for the same reason: before the window exists.
        AppLanguageStartup.RegisterWindowLanguage();
        AppLanguageStartup.ApplySavedLanguage();
        base.OnStartup(e);
        var window = new RemoteEndpointManagerWindow { Title = "FengDriver — 云盘管理" };
        MainWindow = window;
        window.Closed += async (_, _) => { await CleanupAsync(); Shutdown(); };
        window.Show();
        _ = RestoreAutoMountsAsync();
    }

    /// <summary>
    /// Puts back the mounts the user marked for automatic restore. Only those: the rest are offered by the
    /// mount list, because mounting everything at startup would slow it down and a failure here is invisible.
    /// </summary>
    private async Task RestoreAutoMountsAsync()
    {
        try
        {
            var records = await _mountService.Records!.LoadAsync();
            if (records.Count == 0) return;
            var live = await _mountService.ScanAsync();
            var plan = MountRecovery.Plan(records, live.Select(mount => mount.MountPoint).ToList(), WinFspDetector.Detect().Installed);
            var outcome = await MountRestore.RunAsync(_mountService, plan, automaticOnly: true);
            if (outcome.Restored > 0 || outcome.Failed > 0)
                Trace.TraceInformation("FengDriver restored {0} auto-mount(s), {1} failed.", outcome.Restored, outcome.Failed);
            foreach (var failure in outcome.Failures) Trace.TraceWarning("Auto-mount failed: {0}", failure);
        }
        catch (Exception ex) { Trace.TraceError("Unable to restore remembered mounts: " + ex); }
    }

    /// <summary>
    /// Stops only the mounts served by this process's own daemon — mount discovery is scoped to the daemon
    /// that created the mount, so mounts belonging to a running FengSync shell are reported as external and
    /// are left alone. Leaving them out would strand a mount point whose backing daemon just exited.
    /// </summary>
    private async Task CleanupAsync()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0) return;
        try
        {
            var result = await _mountService.StopAllFengSyncMountsAsync();
            if (!result.AllStopped)
            {
                var detail = string.Join("; ", result.Failures.Select(f => $"{f.MountPoint}（PID {f.Pid}）：{f.Reason}"));
                Trace.TraceWarning("FengDriver-owned mounts were not fully stopped during shutdown: " + detail);
            }
        }
        catch (Exception ex) { Trace.TraceError("Unable to stop FengDriver mounts during shutdown: " + ex); }
        try { await _rcloneLifecycle.DisposeAsync(); }
        catch (Exception ex) { Trace.TraceError("Unable to stop the rclone daemon during FengDriver shutdown: " + ex); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // CleanupAsync normally performs this work. Keep a synchronous guard for exits initiated outside
        // the window (for example a system close or a session logoff).
        try
        {
            if (Volatile.Read(ref _shutdownStarted) == 0)
            {
                try { _mountService.StopAllFengSyncMountsAsync().GetAwaiter().GetResult(); }
                catch (Exception ex) { Trace.TraceError("Unable to stop FengDriver mounts during final exit: " + ex); }
                try { _rcloneLifecycle.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                catch (Exception ex) { Trace.TraceError("Unable to stop the rclone daemon during final exit: " + ex); }
            }
        }
        finally { base.OnExit(e); }
    }
}
