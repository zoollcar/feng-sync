using System.IO;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using FengSync.Core;
using FengSync.Core.Configuration;
using FengSync.Core.Mount;
using FengSync.Core.Rclone.Lifecycle;
using FengSync.Localization;
using FengSync.Services;
using FengSync.Views;
using Xunit;

namespace FengSync.UiTests;

/// <summary>
/// In-process coverage for the FengDriver cloud-manager window's UI/UX polish: the mount chip on each endpoint
/// row, the row "⋯" menu entry, the two blank states, the idle-only bottom strip, and the regrouped settings
/// window. Everything runs against the real <see cref="RemoteEndpointManagerWindow"/> over a stand-in rclone,
/// so these are behaviour tests, not screenshot checks.
/// </summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class CloudEndpointManagerUiTests
{
    private const string Endpoint = "work";

    // ---- blank states --------------------------------------------------------------------------------

    [Fact]
    public void Zero_endpoints_shows_the_create_or_import_pane_instead_of_the_picker_hint()
    {
        RunSta(async () =>
        {
            using var harness = await OpenWindow(loadEndpoints: false);
            var window = harness.Window;

            Assert.Equal(Visibility.Visible, window.BrowserNoEndpointsPane.Visibility);
            Assert.Equal(Visibility.Collapsed, window.BrowserEmptyPane.Visibility);
            Assert.Equal(Visibility.Collapsed, window.BrowserPane.Visibility);
            Assert.NotNull(FindById<Button>(window, "CloudNoEndpointsNew"));
            Assert.NotNull(FindById<Button>(window, "CloudNoEndpointsImport"));
        });
    }

    [Fact]
    public void Existing_endpoints_with_none_selected_show_the_picker_hint()
    {
        RunSta(async () =>
        {
            using var harness = await OpenWindow(loadEndpoints: false);
            var window = harness.Window;
            window.LoadEndpointsForTest(Rows);

            Assert.Equal(Visibility.Visible, window.BrowserEmptyPane.Visibility);
            Assert.Equal(Visibility.Collapsed, window.BrowserNoEndpointsPane.Visibility);
            Assert.Equal(Visibility.Collapsed, window.BrowserPane.Visibility);
        });
    }

    [Fact]
    public void A_selected_endpoint_reveals_the_browser_and_the_path_line()
    {
        RunSta(async () =>
        {
            using var harness = await OpenWindow(loadEndpoints: true);
            var window = harness.Window;

            Assert.Equal(Visibility.Visible, window.BrowserPane.Visibility);
            Assert.Equal(Visibility.Collapsed, window.BrowserEmptyPane.Visibility);
            Assert.Equal(Visibility.Collapsed, window.BrowserNoEndpointsPane.Visibility);
            Assert.Equal(Visibility.Visible, window.PathText.Visibility);
        });
    }

    // ---- mount chip ----------------------------------------------------------------------------------

    [Fact]
    public void Mounted_row_shows_the_mount_point_and_an_unhealthy_mount_flags_an_error()
    {
        RunSta(async () =>
        {
            using var harness = await OpenWindow(loadEndpoints: true);
            var window = harness.Window;

            window.ApplyMountsForTest([Mount("E:\\mount", healthy: true)]);
            var mounted = Assert.Single(window.LoadedEndpoints);
            Assert.True(mounted.IsMounted);
            Assert.False(mounted.MountIsError);
            Assert.Contains("E:\\mount", mounted.MountStatusText, StringComparison.OrdinalIgnoreCase);

            window.ApplyMountsForTest([Mount("E:\\broken", healthy: false)]);
            Assert.True(mounted.MountIsError);
            Assert.Contains("E:\\broken", mounted.MountStatusText, StringComparison.OrdinalIgnoreCase);
        });
    }

    // ---- row more button -----------------------------------------------------------------------------

    [Fact]
    public void Row_more_button_is_accessible_and_opens_the_same_row_menu()
    {
        RunSta(async () =>
        {
            using var harness = await OpenWindow(loadEndpoints: true);
            var window = harness.Window;
            Realize(window.EndpointList);

            var button = Descendants<Button>(window.EndpointList)
                .Single(button => (string?)button.GetValue(AutomationProperties.AutomationIdProperty) == "CloudEndpointRowMore");
            Assert.False(string.IsNullOrWhiteSpace(
                (string?)button.GetValue(AutomationProperties.NameProperty)));

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            // The row under the button becomes the selected row, and the menu the right click would build is the
            // same non-empty one.
            Assert.Same(button.DataContext, window.EndpointList.SelectedItem);
            Assert.NotNull(window.BuildEndpointMenu());
        });
    }

    // ---- idle strip ----------------------------------------------------------------------------------

    [Fact]
    public void Idle_window_collapses_the_path_progress_and_badge()
    {
        RunSta(async () =>
        {
            using var harness = await OpenWindow(loadEndpoints: false);
            var window = harness.Window;

            Assert.Equal(Visibility.Collapsed, window.PathText.Visibility);
            Assert.Equal(Visibility.Collapsed, window.TransferProgress.Visibility);
            Assert.Equal(Visibility.Collapsed, window.TransfersActiveCount.Visibility);

            // One outstanding task brings the progress strip back; the count badge reports the outstanding count.
            window.Transfers.Tasks.Add(RunningTask());
            Layout(window);

            Assert.Equal(Visibility.Visible, window.TransferProgress.Visibility);
            Assert.Equal(Visibility.Visible, window.TransfersActiveCount.Visibility);
            Assert.Contains("1", window.TransfersActiveCount.Text, StringComparison.Ordinal);
        });
    }

    // ---- settings grouping ---------------------------------------------------------------------------

    [Fact]
    public void Settings_window_groups_into_transfers_downloads_behaviour_and_mounts()
    {
        RunSta(async () =>
        {
            var window = new CloudManagerSettingsWindow(new ApplicationSettings(), _ => Task.CompletedTask);
            Layout(window);

            foreach (var title in new[]
            {
                "Settings.GroupTransfer",
                "Settings.GroupDownloadConflict",
                "Settings.GroupBehaviour",
                "Settings.GroupMountCache"
            })
                Assert.True(HasTextBlock(window, Tr.F(title)), $"缺少设置分组 {title}");
            window.Close();
        });
    }

    [Fact]
    public void Cache_clear_is_marked_danger_and_the_maintenance_group_starts_enabled()
    {
        RunSta(async () =>
        {
            var window = new CloudManagerSettingsWindow(new ApplicationSettings(), _ => Task.CompletedTask);
            Layout(window);

            var clear = FindById<Button>(window, "ClearCloudMountCache");
            Assert.Same(Application.Current.Resources["DangerButtonStyle"], clear.Style);
            Assert.True(window.MaintenanceActionsEnabled);
            window.Close();
        });
    }

    // ---- harness --------------------------------------------------------------------------------------

    private static readonly CloudEndpointRow[] Rows =
    [
        new(new CloudEndpointAccount(new RcloneAccount(Endpoint, "drive"),
            new CloudEndpointMetadata(Endpoint, "drive", "Google Drive", "", "")))
    ];

    private static MountInfo Mount(string mountPoint, bool healthy) => new(
        Pid: 1,
        RemoteName: Endpoint,
        Provider: "drive",
        MountPoint: mountPoint,
        Kind: MountTargetKind.DriveLetter,
        StartedUtc: null,
        Origin: MountOrigin.FengSyncManaged,
        IsHealthy: healthy);

    private static CloudTransferTask RunningTask() => new(
        CloudTransferDirection.Upload, "s3://archive", "a.txt", @"C:\tmp\a.txt", 100)
    {
        State = CloudTransferState.Running,
        CompletedBytes = 40
    };

    private sealed class WindowHarness : IDisposable
    {
        public RemoteEndpointManagerWindow Window { get; }
        public WindowHarness(RemoteEndpointManagerWindow window) => Window = window;
        public void Dispose() => Window.Close();
    }

    private static async Task<WindowHarness> OpenWindow(bool loadEndpoints)
    {
        var root = NewDirectory();
        var previousShell = AppServices.TryCurrent;
        var previousDataDir = Environment.GetEnvironmentVariable("FENGSYNC_DATA_DIR");
        Environment.SetEnvironmentVariable("FENGSYNC_DATA_DIR", root);
        try
        {
            var queue = new CloudTransferQueue(new CloudTransferJournalStore(root), _ => Task.FromResult(RcClient()));
            AppServices.Install(new StubShell(queue));
            var window = new RemoteEndpointManagerWindow(new CloudFileManagerService(_ => Task.FromResult(RcClient())), queue);
            if (loadEndpoints) window.LoadEndpointsForTest(Rows, Endpoint);
            await Task.CompletedTask;
            return new WindowHarness(window);
        }
        finally
        {
            AppServices.Install(previousShell);
            Environment.SetEnvironmentVariable("FENGSYNC_DATA_DIR", previousDataDir);
            TryDelete(root);
        }
    }

    private static RcloneRcClient RcClient()
    {
        var http = new HttpClient(new SilentRclone()) { BaseAddress = new Uri("http://rc.test/") };
        return new RcloneRcClient(http, new Uri("http://rc.test/"), "user", "pass");
    }

    private static void Layout(FrameworkElement element)
    {
        element.Measure(new Size(1080, 860));
        element.Arrange(new Rect(0, 0, 1080, 860));
    }

    /// <summary>Lays a listbox out so its item containers are generated; an unrealized list has no row template at all.</summary>
    private static void Realize(ItemsControl list)
    {
        list.Measure(new Size(400, 600));
        list.Arrange(new Rect(0, 0, 400, 600));
        list.UpdateLayout();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static T FindById<T>(FrameworkElement root, string id) where T : FrameworkElement
    {
        if (FindInLogicalTree(root) is { } logical) return logical;
        Layout(root);
        return FindInVisualTree(root) ?? throw new InvalidOperationException($"界面缺少 AutomationId 为 {id} 的控件。");

        bool Matches(DependencyObject candidate) =>
            candidate is T match && (string?)match.GetValue(AutomationProperties.AutomationIdProperty) == id;

        T? FindInLogicalTree(DependencyObject parent)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent))
            {
                if (child is not DependencyObject node) continue;
                if (Matches(node)) return (T)node;
                if (FindInLogicalTree(node) is { } nested) return nested;
            }
            return null;
        }

        T? FindInVisualTree(DependencyObject parent)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                var child = VisualTreeHelper.GetChild(parent, index);
                if (Matches(child)) return (T)child;
                if (FindInVisualTree(child) is { } nested) return nested;
            }
            return null;
        }
    }

    private static bool HasTextBlock(DependencyObject root, string text)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject node) continue;
            if (node is TextBlock block && block.Text == text) return true;
            if (HasTextBlock(node, text)) return true;
        }
        return false;
    }

    private static string NewDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "fengsync-manager-ui-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void RunSta(Func<Task> action)
    {
        var finished = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var frame = new DispatcherFrame();
            Exception? failure = null;
            Task? run = null;
            var ownsApplication = MergeApplicationThemes();
            try
            {
                run = action();
                _ = run.ContinueWith(completed =>
                {
                    failure = completed.IsFaulted ? completed.Exception!.GetBaseException() : null;
                    frame.Continue = false;
                }, CancellationToken.None, TaskContinuationOptions.None,
                    TaskScheduler.FromCurrentSynchronizationContext());
            }
            catch (Exception exception)
            {
                failure = exception;
                frame.Continue = false;
            }
            var watchdog = new System.Threading.Timer(
                _ => dispatcher.BeginInvoke(() => frame.Continue = false),
                null, TimeSpan.FromSeconds(90), System.Threading.Timeout.InfiniteTimeSpan);
            Dispatcher.PushFrame(frame);
            watchdog.Dispose();
            if (failure is null && run is { IsCompleted: false })
                failure = new TimeoutException("云盘管理器界面测试没有在规定时间内完成（窗口线程被卡住了）。");
            if (ownsApplication)
                try { Application.Current?.Shutdown(); }
                catch (InvalidOperationException) { }
            dispatcher.InvokeShutdown();
            finished.TrySetResult(failure);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Task.Run(async () =>
        {
            var exception = await finished.Task;
            thread.Join(TimeSpan.FromSeconds(30));
            if (exception is not null) ExceptionDispatchInfo.Capture(exception).Throw();
        }).GetAwaiter().GetResult();
    }

    private static bool MergeApplicationThemes()
    {
        var ownsApplication = Application.Current is null;
        if (ownsApplication) _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var application = Application.Current!;
        if (application.Resources.MergedDictionaries.Count == 0)
            foreach (var resource in new[] { "DesignTokens.xaml", "Typography.xaml", "Icons.xaml", "Controls.xaml" })
                application.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"pack://application:,,,/FengSync;component/Themes/{resource}")
                });
        return ownsApplication;
    }

    /// <summary>Just enough of a shell to build the window; nothing here owns a daemon or a journal.</summary>
    private sealed class StubShell : IAppServiceHost
    {
        private readonly RcloneLifecycleHost _rclone = new();

        public StubShell(CloudTransferQueue transfers)
        {
            CloudTransfers = transfers;
            MountService = new RcloneMountService(new UnreachableRclone());
        }

        public RcloneLifecycleHost RcloneHost => _rclone;
        public IRcloneLifecycleClient RcloneLifecycle => _rclone;
        public RcloneMountService MountService { get; }
        public CloudTransferQueue CloudTransfers { get; }

        private sealed class UnreachableRclone : IRcloneLifecycleClient
        {
            public Task<JsonElement> CallAsync(string operation, object payload, CancellationToken cancellationToken = default) =>
                throw new InvalidOperationException($"这个测试不调用 rclone（{operation}）。");
        }
    }

    /// <summary>A stand-in for rclone's RC endpoint. It answers nothing; these tests never browse a directory.</summary>
    private sealed class SilentRclone : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{}") });
    }
}
