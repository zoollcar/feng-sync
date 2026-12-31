using System.IO;
using System.Windows;
using FengSync.Core.Mount;
using FengSync.Core.Rclone.Lifecycle;
using FengSync.Services;
using FengSync.Views;
using Xunit;

namespace FengSync.UiTests;

/// <summary>
/// The desktop product ships three executable entry points in one folder: FengSync (file synchronization),
/// FengDriver (standalone cloud drive manager) and FengLan (standalone LAN transfer window). These tests pin
/// the things that rot silently when entry points are split or renamed — that the build really emits every
/// exe next to FengSync.exe, and that shared windows are hosted by shells that are not the main <c>App</c>.
/// </summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class DesktopEntryPointTests
{
    [Fact]
    public void The_build_emits_all_entry_points_alongside_the_main_shell()
    {
        var testFolder = new DirectoryInfo(
            AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        // A release folder entry point must be launchable from one folder: the exe, its assembly and its
        // runtime config. A missing runtimeconfig.json is the classic "works in the IDE, not from the zip".
        var requiredFiles = new[]
        {
            "FengSync.exe",
            "FengDriver.exe", "FengDriver.dll", "FengDriver.runtimeconfig.json",
            "FengLan.exe", "FengLan.dll", "FengLan.runtimeconfig.json"
        };
        foreach (var required in requiredFiles)
            Assert.True(File.Exists(Path.Combine(testFolder.FullName, required)), $"构建输出缺少 {required}：{testFolder.FullName}");

        // Both standalone entry points are also copied beside the main shell, which is the release zip layout.
        var shellFolder = MainShellOutputFolder(testFolder);
        foreach (var required in requiredFiles)
            Assert.True(File.Exists(Path.Combine(shellFolder, required)), $"主程序输出目录缺少 {required}：{shellFolder}");
    }

    [Fact]
    public void All_shells_install_the_same_application_services()
    {
        // The main shell and the standalone entry points must satisfy the same host contract; that shared
        // contract is what lets shared windows run under any of them without casting to the main App.
        Assert.True(typeof(IAppServiceHost).IsAssignableFrom(typeof(App)), "主程序 App 必须实现 IAppServiceHost。");

        var driver = typeof(FengSync.FengDriver.FengDriverApp);
        Assert.True(typeof(Application).IsAssignableFrom(driver), "FengDriver 入口必须是一个 WPF Application。");
        Assert.True(typeof(IAppServiceHost).IsAssignableFrom(driver), "FengDriver 入口必须自己安装 IAppServiceHost。");

        var lan = typeof(FengSync.FengLan.FengLanApp);
        Assert.True(typeof(Application).IsAssignableFrom(lan), "FengLan 入口必须是一个 WPF Application。");
        Assert.True(typeof(IAppServiceHost).IsAssignableFrom(lan), "FengLan 入口必须自己安装 IAppServiceHost。");
        Assert.True(typeof(ILanTransferShell).IsAssignableFrom(lan), "FengLan 入口必须接管局域网快传窗口的生命周期。");
    }

    [Fact]
    public void The_sync_shell_no_longer_links_to_the_separate_programs()
    {
        var mainWindow = Path.Combine(RepositoryRoot(), "src", "FengSync", "Views", "MainWindow.xaml");
        var xaml = File.ReadAllText(mainWindow);
        Assert.DoesNotContain("AutomationProperties.AutomationId=\"RemoteEndpointsButton\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AutomationProperties.AutomationId=\"LanTransferButton\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void The_cloud_manager_window_uses_the_installed_shell_services_instead_of_App()
    {
        RunSta(() =>
        {
            var previous = AppServices.TryCurrent;
            var journalRoot = NewDirectory();
            try
            {
                var shell = new StubShell(new CloudTransferQueue(new CloudTransferJournalStore(journalRoot)));
                AppServices.Install(shell);
                EnsureApplicationResources();

                // The regression this guards: the window used to cast Application.Current to the main
                // shell's App. Here the only Application is a bare one, so that cast would throw — a
                // successful construction is the assertion.
                var window = new RemoteEndpointManagerWindow();

                // And it must drive its progress bar from the shell's shared queue, not from a private copy:
                // a task added to the installed queue has to move the window's bar.
                shell.CloudTransfers.Tasks.Add(new CloudTransferTask(
                    CloudTransferDirection.Upload, "s3://archive", "a.txt", @"C:\tmp\a.txt", 100)
                {
                    State = CloudTransferState.Running,
                    CompletedBytes = 40
                });
                // ClearFinished raises OverallPercentage without moving any bytes, so no rclone is needed.
                shell.CloudTransfers.ClearFinished();
                Assert.Equal(40d, window.TransferProgress.Value);

                window.Close();
            }
            finally
            {
                AppServices.Install(previous);
                TryDelete(journalRoot);
            }
        });
    }

    /// <summary>
    /// A shell host without a WPF Application or an rclone daemon: the rclone host is only started on
    /// first use, so this stands in for FengDriver/FengLan without spawning any process.
    /// </summary>
    private sealed class StubShell : IAppServiceHost
    {
        private readonly RcloneLifecycleHost _rclone = new();

        public StubShell(CloudTransferQueue transfers)
        {
            CloudTransfers = transfers;
            MountService = new RcloneMountService(_rclone);
        }

        public RcloneLifecycleHost RcloneHost => _rclone;
        public IRcloneLifecycleClient RcloneLifecycle => _rclone;
        public RcloneMountService MountService { get; }
        public CloudTransferQueue CloudTransfers { get; }
    }

    /// <summary>The main shell's own output folder: <c>src/FengSync/bin/&lt;configuration&gt;/&lt;tfm&gt;</c>.</summary>
    private static string MainShellOutputFolder(DirectoryInfo testFolder)
    {
        var root = new DirectoryInfo(RepositoryRoot());
        var outputRoot = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return Path.Combine(root.FullName, "src", "FengSync", "bin", outputRoot.Parent!.Name, outputRoot.Name);
    }

    private static string RepositoryRoot()
    {
        foreach (var startDirectory in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            for (var directory = new DirectoryInfo(startDirectory); directory is not null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "FengSync.sln")))
                    return directory.FullName;
        }
        throw new DirectoryNotFoundException($"未能定位 FengSync.sln：{AppContext.BaseDirectory}");
    }

    /// <summary>
    /// The windows rely on the shared theme dictionaries that the main shell merges in App.xaml. A test
    /// process has no App, so install them on whichever Application already exists (never a second one:
    /// WPF allows a single Application per AppDomain).
    /// </summary>
    private static void EnsureApplicationResources()
    {
        var application = Application.Current ?? new Application();
        if (application.Resources.MergedDictionaries.Count > 0) return;
        foreach (var resource in new[] { "DesignTokens.xaml", "Typography.xaml", "Icons.xaml", "Controls.xaml" })
            application.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/FengSync;component/Themes/{resource}")
            });
    }

    private static string NewDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "fengsync-entrypoint-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
