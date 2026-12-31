using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using FengSync.Core.Mount;
using FengSync.Core.Rclone.Lifecycle;
using FengSync.Localization;
using FengSync.Services;
using FengSync.Views;

namespace FengSync.FengLan;

/// <summary>
/// Standalone FengLan entry point: opens only the LAN transfer window, without the main FengSync window
/// or its SFTP/rclone services. Like FengDriver, it installs its own <see cref="IAppServiceHost"/> and
/// supplies the lifecycle hook <see cref="LanTransferWindow"/> needs while its listener is running.
/// </summary>
public partial class FengLanApp : Application, IAppServiceHost, ILanTransferShell
{
    private readonly RcloneLifecycleHost _rcloneLifecycle = new();
    private readonly RcloneMountService _mountService;
    private readonly CloudTransferQueue _cloudTransfers = new(history: new CloudTransferHistoryRepository());
    private Mutex? _singleInstance;
    private bool _ownsSingleInstance;
    private LanTransferWindow? _window;
    private int _shutdownStarted;

    public FengLanApp()
    {
        // The LAN window does not use rclone, but keeping the host contract lets shared windows and tests
        // treat every entry point the same way. The daemon itself is still created lazily on first use.
        _mountService = new RcloneMountService(_rcloneLifecycle, records: new MountRecordStore());
        AppServices.Install(this);
        // The window coordinates listener teardown before the dispatcher is torn down.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            _singleInstance = new Mutex(initiallyOwned: true, name: @"Local\FengSync.FengLan.SingleInstance", out var createdNew);
            _ownsSingleInstance = createdNew;
        }
        catch (Exception ex)
        {
            // A restricted desktop may reject a named mutex; opening the window is still better than refusing to start.
            Trace.TraceWarning("Unable to create the FengLan single-instance mutex: " + ex);
            _ownsSingleInstance = true;
        }
    }

    private bool IsPrimaryInstance => _singleInstance is null || _ownsSingleInstance;

    public RcloneLifecycleHost RcloneHost => _rcloneLifecycle;
    public IRcloneLifecycleClient RcloneLifecycle => _rcloneLifecycle;
    public RcloneMountService MountService => _mountService;
    public CloudTransferQueue CloudTransfers => _cloudTransfers;

    public void LatchLanTransfer(LanTransferWindow window) => _window = window;

    public void ReleaseLanTransfer(LanTransferWindow window)
    {
        if (ReferenceEquals(_window, window)) _window = null;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // Same software-rendering fallback as the main shell.
        System.Windows.Media.RenderOptions.ProcessRenderMode =
            Environment.GetEnvironmentVariable("FENGSYNC_FORCE_SOFTWARE_RENDERING") == "1"
                ? System.Windows.Interop.RenderMode.SoftwareOnly
                : System.Windows.Interop.RenderMode.Default;
        // Same two steps as the main shell, and for the same reason: before the window exists.
        AppLanguageStartup.RegisterWindowLanguage();
        AppLanguageStartup.ApplySavedLanguage();
        base.OnStartup(e);
        if (!IsPrimaryInstance)
        {
            ActivateExistingInstance();
            Shutdown();
            return;
        }
        _window = LanTransferWindow.Show(this);
        MainWindow = _window;
        _window.Closed += async (_, _) => { await CleanupAsync(); Shutdown(); };
    }

    private async Task CleanupAsync()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0) return;
        try
        {
            var window = _window;
            if (window is not null) await window.ShutdownAsync();
        }
        catch (Exception ex) { Trace.TraceError("Unable to stop the LAN transfer listener during shutdown: " + ex); }
        finally
        {
            try { await _rcloneLifecycle.DisposeAsync(); }
            catch (Exception ex) { Trace.TraceError("Unable to stop the rclone lifecycle host during shutdown: " + ex); }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (Volatile.Read(ref _shutdownStarted) == 0)
            {
                try { _window?.ShutdownAsync().GetAwaiter().GetResult(); }
                catch (Exception ex) { Trace.TraceError("Unable to stop the LAN transfer listener during final exit: " + ex); }
                try { _rcloneLifecycle.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                catch (Exception ex) { Trace.TraceError("Unable to stop the rclone lifecycle host during final exit: " + ex); }
            }
            if (_ownsSingleInstance && _singleInstance is not null)
            {
                try { _singleInstance.ReleaseMutex(); }
                catch (ApplicationException) { }
            }
            _singleInstance?.Dispose();
        }
        finally { base.OnExit(e); }
    }

    private static void ActivateExistingInstance()
    {
        // The second launch may arrive while the first window is still being created, so retry briefly.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var handle = FindExistingWindow();
            if (handle != IntPtr.Zero)
            {
                if (IsIconic(handle)) ShowWindow(handle, SW_RESTORE);
                SetForegroundWindow(handle);
                return;
            }
            Thread.Sleep(100);
        }
    }

    private static IntPtr FindExistingWindow()
    {
        var currentProcessId = Environment.ProcessId;
        var found = IntPtr.Zero;
        EnumWindows((hWnd, _) =>
        {
            GetWindowThreadProcessId(hWnd, out var processId);
            if (processId == currentProcessId || !IsWindowVisible(hWnd)) return true;
            try
            {
                using var process = Process.GetProcessById((int)processId);
                if (!process.ProcessName.Equals("FengLan", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (ArgumentException) { return true; }
            found = hWnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private const int SW_RESTORE = 9;
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
