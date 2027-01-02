using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using FengSync.Core;
using FengSync.Core.Configuration;
using FengSync.Core.Mount;
using FengSync.Localization;
using FengSync.Services;
using Microsoft.Win32;

namespace FengSync.Views;

/// <summary>
/// The cloud manager's own settings window. Split out from the main shell's Settings Center so the three
/// entry points each have their own settings surface: this one owns the cloud browser's transfer options and
/// the mount maintenance actions that used to sit on the mount tab (restore, remount, cache location and
/// clearing).
/// </summary>
public partial class CloudManagerSettingsWindow : Window
{
    private readonly Func<ApplicationSettings, Task> _apply;
    private readonly RcloneMountService? _mountService;
    private readonly bool _winFspInstalled = WinFspDetector.Detect().Installed;
    private readonly ObservableCollection<MountInfo> _failedMounts = [];
    private ApplicationSettings _initial;
    private bool _applying;
    private bool _mountBusy;
    private IReadOnlyList<MountRestorePlanItem> _restorePlan = [];
    private IReadOnlyList<MountInfo> _mounts = [];
    private MountCacheUsage? _cacheUsage;
    private TextBox? _downloadDirectoryBox;
    private TextBlock _cacheText = null!;
    private TextBlock _pendingText = null!;
    private TextBlock _statusText = null!;
    private TextBlock _noFailedText = null!;
    private ListBox _failedMountList = null!;
    private StackPanel _maintenancePanel = null!;
    private Button _restoreButton = null!;
    private Button _reconnectButton = null!;
    private Button _clearCacheButton = null!;

    public CloudManagerSettingsWindow(
        ApplicationSettings initial,
        Func<ApplicationSettings, Task> apply,
        RcloneMountService? mountService = null)
    {
        _initial = initial;
        _apply = apply;
        _mountService = mountService;
        InitializeComponent();
        BuildPage();
        Loaded += async (_, _) => await RefreshMountStateAsync();
    }

    private void BuildPage()
    {
        var sp = new StackPanel { Margin = new Thickness(0) };
        var caption = (Style)Application.Current.Resources["CaptionTextStyle"];
        var section = (Style)Application.Current.Resources["SectionTitleTextStyle"];

        sp.Children.Add(NewHeader(Tr.F("Settings.CloudWindowTitle"), section));
        sp.Children.Add(new TextBlock
        {
            Text = Tr.F("Settings.CloudIntro"),
            Style = caption,
            TextWrapping = TextWrapping.Wrap
        });

        // 传输: concurrency, retry, rate limits, time window and the post-transfer action all govern how bytes move.
        var transfer = NewGroup(Tr.F("Settings.GroupTransfer"), section);
        transfer.Children.Add(NewLabeledRow(Tr.F("Settings.CloudConcurrency"), NewTextBox("SettingsCloudConcurrency", _initial.CloudMaxConcurrentTransfers.ToString()), caption));
        transfer.Children.Add(NewLabeledRow(Tr.F("Settings.CloudRetry"), NewTextBox("SettingsCloudRetry", _initial.CloudRetryCount.ToString()), caption));
        transfer.Children.Add(Hint(Tr.F("Settings.CloudConcurrencyHint"), caption));
        transfer.Children.Add(NewLabeledRow(Tr.F("Settings.UploadLimit"), NewTextBox("SettingsCloudUploadLimit",
            _initial.CloudUploadLimitBytesPerSecond > 0 ? ByteSize.Format(_initial.CloudUploadLimitBytesPerSecond) : ""), caption));
        transfer.Children.Add(NewLabeledRow(Tr.F("Settings.DownloadLimit"), NewTextBox("SettingsCloudDownloadLimit",
            _initial.CloudDownloadLimitBytesPerSecond > 0 ? ByteSize.Format(_initial.CloudDownloadLimitBytesPerSecond) : ""), caption));
        transfer.Children.Add(Hint(Tr.F("Settings.RateLimitHint"), caption));
        transfer.Children.Add(NewLabeledRow(Tr.F("Settings.WindowStart"), NewTextBox("SettingsCloudWindowStart",
            _initial.CloudTransferTimeWindow?.Start.ToString("HH\\:mm") ?? ""), caption));
        transfer.Children.Add(NewLabeledRow(Tr.F("Settings.WindowEnd"), NewTextBox("SettingsCloudWindowEnd",
            _initial.CloudTransferTimeWindow?.End.ToString("HH\\:mm") ?? ""), caption));
        transfer.Children.Add(Hint(Tr.F("Settings.WindowHint"), caption));
        var afterTransfer = NewComboBox("SettingsCloudAfterTransfer", 220, (int)_initial.CloudAfterTransfer,
            [.. Enum.GetValues<CloudAfterTransferAction>().Select(CloudPostTransferAction.Describe)]);
        transfer.Children.Add(NewLabeledRow(Tr.F("Settings.AfterTransfer"), afterTransfer, caption));
        transfer.Children.Add(Hint(Tr.F("Settings.AfterTransferHint"), caption));
        sp.Children.Add(transfer);

        // 下载与冲突: where downloads land and how same-name files are resolved.
        var download = NewGroup(Tr.F("Settings.GroupDownloadConflict"), section);
        var folder = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        folder.Children.Add(new TextBlock { Text = Tr.F("Settings.DefaultDownloadDirectory"), Style = caption, Margin = new Thickness(0, 0, 0, 6) });
        var dock = new DockPanel();
        var browse = NewButton("SettingsCloudDownloadBrowse", Tr.F("Settings.Browse"), SecondaryStyle(), 90);
        browse.Click += BrowseDownloadDirectory_Click;
        DockPanel.SetDock(browse, Dock.Right);
        dock.Children.Add(browse);
        _downloadDirectoryBox = NewTextBox("SettingsCloudDownloadDirectory", _initial.CloudDownloadDirectory ?? "");
        dock.Children.Add(_downloadDirectoryBox);
        folder.Children.Add(dock);
        folder.Children.Add(Hint(Tr.F("Settings.DownloadHint"), caption));
        download.Children.Add(folder);
        var conflict = NewComboBox("SettingsCloudConflict", 220, SettingsWindow.ConflictIndex(_initial.CloudUploadConflict),
            [Tr.F("Settings.ConflictAsk"), Tr.F("Settings.ConflictOverwrite"), Tr.F("Settings.ConflictSkip"), Tr.F("Settings.ConflictKeepBoth")]);
        download.Children.Add(NewLabeledRow(Tr.F("Settings.ConflictTarget"), conflict, caption));
        sp.Children.Add(download);

        // 行为: proxy, notifications and startup resume are how the program behaves around the transfers.
        var behaviour = NewGroup(Tr.F("Settings.GroupBehaviour"), section);
        behaviour.Children.Add(NewLabeledRow(Tr.F("Settings.ProxyServer"), NewTextBox("SettingsCloudProxy", _initial.RcloneProxy ?? ""), caption));
        behaviour.Children.Add(Hint(Tr.F("Settings.ProxyHint"), caption));
        behaviour.Children.Add(NewCheckbox("SettingsCloudNotify", Tr.F("Settings.CloudNotify"), _initial.CloudNotifyOnCompletion));
        behaviour.Children.Add(NewCheckbox("SettingsCloudResumeOnStartup", Tr.F("Settings.CloudResumeOnStartup"), _initial.CloudResumeOnStartup));
        sp.Children.Add(behaviour);

        // 挂载与缓存: the VFS cache and the three recovery actions live together, separate from the transfer rules.
        var mount = NewGroup(Tr.F("Settings.GroupMountCache"), section);
        mount.Children.Add(NewLabeledRow(Tr.F("Settings.MountCacheLimit"), NewTextBox("SettingsMountCacheLimit",
            _initial.MountCacheMaxSizeBytes > 0 ? ByteSize.Format(_initial.MountCacheMaxSizeBytes) : ""), caption));
        mount.Children.Add(Hint(Tr.F("Settings.MountCacheHint"), caption));
        _cacheText = new TextBlock { Style = caption, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        AutomationProperties.SetAutomationId(_cacheText, "CloudSettingsMountCache");
        mount.Children.Add(_cacheText);

        // The maintenance actions own one panel so a running operation can disable all three together; each
        // action keeps its own one-line description, and the cache-clear action is styled as destructive.
        _maintenancePanel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };

        _pendingText = new TextBlock { Style = caption, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        AutomationProperties.SetAutomationId(_pendingText, "CloudMountPending");
        _maintenancePanel.Children.Add(_pendingText);
        _restoreButton = NewButton("RestoreCloudMounts", Tr.F("Mgr.RestoreMounts"), SecondaryStyle(), 120);
        AutomationProperties.SetName(_restoreButton, Tr.F("Mgr.RestoreMountsName"));
        _restoreButton.Click += RestoreMounts_Click;
        _maintenancePanel.Children.Add(_restoreButton);
        _maintenancePanel.Children.Add(Hint(Tr.F("Settings.RestoreMountsHint"), caption));

        _maintenancePanel.Children.Add(new TextBlock { Text = Tr.F("Settings.FailedMounts"), Style = caption, Margin = new Thickness(0, 14, 0, 4) });
        _noFailedText = new TextBlock { Text = Tr.F("Settings.NoFailedMounts"), Style = caption, Visibility = Visibility.Collapsed };
        _maintenancePanel.Children.Add(_noFailedText);
        _failedMountList = new ListBox
        {
            MaxHeight = 140,
            MinHeight = 60,
            DisplayMemberPath = "Display",
            ItemsSource = _failedMounts,
            Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetAutomationId(_failedMountList, "CloudSettingsFailedMounts");
        _failedMountList.SelectionChanged += (_, _) => UpdateMountButtons();
        _maintenancePanel.Children.Add(_failedMountList);
        _reconnectButton = NewButton("ReconnectCloudMount", Tr.F("Mgr.ReconnectMount"), SecondaryStyle(), 120);
        AutomationProperties.SetName(_reconnectButton, Tr.F("Mgr.ReconnectMountName"));
        _reconnectButton.Click += ReconnectMount_Click;
        _maintenancePanel.Children.Add(_reconnectButton);
        _maintenancePanel.Children.Add(Hint(Tr.F("Settings.ReconnectMountsHint"), caption));

        _clearCacheButton = NewButton("ClearCloudMountCache", Tr.F("Mgr.ClearCache"), DangerStyle(), 120);
        AutomationProperties.SetName(_clearCacheButton, Tr.F("Mgr.ClearCacheName"));
        _clearCacheButton.Click += ClearMountCache_Click;
        _maintenancePanel.Children.Add(_clearCacheButton);
        _maintenancePanel.Children.Add(Hint(Tr.F("Settings.ClearCacheHint"), caption));

        _statusText = new TextBlock { Style = caption, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetAutomationId(_statusText, "CloudSettingsMountStatus");
        _maintenancePanel.Children.Add(_statusText);
        mount.Children.Add(_maintenancePanel);
        sp.Children.Add(mount);

        ContentHost.Children.Add(sp);
        UpdateMountButtons();
    }

    private async Task RefreshMountStateAsync()
    {
        if (_mountService is null) { UpdateMountButtons(); return; }
        try
        {
            var mounts = await _mountService.ScanAsync();
            _mounts = mounts;
            var records = _mountService.Records is null ? [] : await _mountService.Records.LoadAsync();
            _restorePlan = MountRecovery.Plan(records, mounts.Select(mount => mount.MountPoint).ToList(), _winFspInstalled);
            _pendingText.Text = MountRecovery.DescribePending(_restorePlan.Count(item => item.CanRestore));
            _failedMounts.Clear();
            // Only a mount this application owns can be re-created: an external one has no recorded options.
            foreach (var mount in mounts.Where(mount => mount.CanUnmount && !mount.IsHealthy)) _failedMounts.Add(mount);
            _failedMountList.Visibility = _failedMounts.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            _noFailedText.Visibility = _failedMounts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var usage = await Task.Run(() => MountCacheInspector.Measure(MountOptions.CacheRoot));
            _cacheUsage = usage;
            _cacheText.Text = MountCacheInspector.Describe(usage, _initial.MountCacheMaxSizeBytes);
        }
        catch (Exception ex) { _statusText.Text = Tr.Format("Mgr.MountScanFailed", RcloneUiError.Describe(ex, "mount-scan-settings")); }
        UpdateMountButtons();
    }

    /// <summary>Whether the three maintenance actions are clickable; disabled while a maintenance action runs.</summary>
    internal bool MaintenanceActionsEnabled => _maintenancePanel.IsEnabled;

    private void UpdateMountButtons()
    {
        // The whole maintenance group goes disabled while any action runs, so a second click cannot interleave
        // with the scan or the cache clear; the status line carries the busy message.
        _maintenancePanel.IsEnabled = !_mountBusy;
        _restoreButton.IsEnabled = _mountService is not null && _restorePlan.Any(item => item.CanRestore) && !_mountBusy;
        _reconnectButton.IsEnabled = _mountService is not null
            && _failedMountList.SelectedItem is MountInfo { CanUnmount: true, IsHealthy: false } && !_mountBusy;
        _clearCacheButton.IsEnabled = !_mountBusy;
    }

    private MountRecord? FindRecord(string mountPoint) => _restorePlan
        .Select(item => item.Record)
        .FirstOrDefault(record => string.Equals(record.MountPoint, mountPoint, StringComparison.OrdinalIgnoreCase));

    private async void RestoreMounts_Click(object sender, RoutedEventArgs e)
    {
        if (_mountService is null || _mountBusy) return;
        var restorable = _restorePlan.Where(item => item.CanRestore).ToList();
        if (restorable.Count == 0) { _statusText.Text = Tr.F("Mgr.NoMountsToRestore"); return; }
        var detail = string.Join("\n", restorable.Select(item => $" · {item.Record.RemoteName} → {item.Record.MountPoint}"));
        if (!TextPrompt.Confirm(this, Tr.F("Mgr.RestoreMountsTitle"), Tr.Format("Mgr.RestoreMountsPrompt", restorable.Count, detail))) return;
        _mountBusy = true;
        UpdateMountButtons();
        _statusText.Text = Tr.Format("Mgr.RestoringMounts", restorable.Count);
        try
        {
            var outcome = await MountRestore.RunAsync(_mountService, _restorePlan);
            await RefreshMountStateAsync();
            _statusText.Text = outcome.Failed == 0
                ? outcome.Describe()
                : outcome.Describe() + "\n" + string.Join("\n", outcome.Failures.Select(failure => " · " + failure));
        }
        catch (Exception ex) { _statusText.Text = Tr.Format("Mgr.MountRestoreFailed", RcloneUiError.Describe(ex, "mount-restore")); }
        finally { _mountBusy = false; UpdateMountButtons(); }
    }

    /// <summary>
    /// Re-creates a mount whose point is no longer usable. Never automatic: a silent background remount would
    /// hide the outage the user needs to see, and a mount whose network is down would be re-created forever.
    /// </summary>
    private async void ReconnectMount_Click(object sender, RoutedEventArgs e)
    {
        if (_mountService is null || _mountBusy) return;
        if (_failedMountList.SelectedItem is not MountInfo mount) { _statusText.Text = Tr.F("Mgr.PickMountToReconnect"); return; }
        if (!mount.CanUnmount)
        {
            MessageBox.Show(Tr.F("Mgr.ExternalMountNotice"), Tr.F("Mgr.ReconnectMountTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (mount.IsHealthy) { _statusText.Text = Tr.Format("Mgr.MountHealthy", mount.MountPoint); return; }
        if (!TextPrompt.Confirm(this, Tr.F("Mgr.ReconnectMountTitle"), MountReconnect.Explain(mount) + "\n\n" + Tr.F("Mgr.ReconnectMountTail"), danger: true)) return;

        var record = FindRecord(mount.MountPoint);
        var target = record is null
            ? new MountTarget(mount.RemoteName, mount.Provider, mount.MountPoint, mount.Kind)
            : new MountTarget(record.RemoteName, record.Provider, record.MountPoint, record.Kind, record.RootPath);
        _mountBusy = true;
        UpdateMountButtons();
        _statusText.Text = Tr.Format("Mgr.ReconnectingMount", mount.MountPoint);
        try
        {
            // forget: false — a reconnect is not the user saying they no longer want this mount, so the record
            // (and its auto-mount choice) has to survive the unmount half.
            var stopped = await _mountService.UnmountAsync(mount, forget: false);
            if (!stopped.AllStopped)
            {
                _statusText.Text = Tr.F("Mgr.ReconnectAborted") + "\n"
                    + string.Join("\n", stopped.Failures.Select(failure => Tr.Format("Mgr.BulletField", failure.MountPoint, failure.Reason)));
                return;
            }
            var result = await _mountService.MountAsync(new MountRequest(target, record?.Options));
            await RefreshMountStateAsync();
            _statusText.Text = MountStatusLine.Describe(target, result);
        }
        catch (Exception ex)
        {
            var message = RcloneUiError.Describe(ex, "mount-reconnect");
            _statusText.Text = Tr.Format("Mgr.MountReconnectFailed", message);
            MessageBox.Show(message, Tr.F("Mgr.ReconnectMountTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _mountBusy = false; UpdateMountButtons(); }
    }

    /// <summary>
    /// Empties the daemon-wide VFS cache. Confirmed first and described as global, because it is: rclone fixes
    /// its cache root once per process, so "clear the cache" cannot mean "clear this mount's cache", and the
    /// next read of anything cached re-downloads it.
    /// </summary>
    private async void ClearMountCache_Click(object sender, RoutedEventArgs e)
    {
        if (_mountBusy) return;
        var usage = _cacheUsage ?? MountCacheInspector.Measure(MountOptions.CacheRoot);
        if (usage.IsEmpty) { _statusText.Text = Tr.Format("Mgr.CacheAlreadyEmpty", usage.Root); return; }
        if (!TextPrompt.Confirm(this, Tr.F("Mgr.ClearCacheTitle"),
            Tr.Format("Mgr.ClearCachePrompt", usage.Files, ByteSize.Format(usage.Bytes), usage.Root),
            danger: true)) return;
        _mountBusy = true;
        UpdateMountButtons();
        _statusText.Text = Tr.F("Mgr.ClearingCache");
        try
        {
            var removed = await Task.Run(() => MountCacheInspector.Clear(usage.Root));
            await RefreshMountStateAsync();
            _statusText.Text = removed == usage.Files
                ? Tr.Format("Mgr.CacheCleared", removed)
                : Tr.Format("Mgr.CacheClearedPartial", removed, usage.Files);
        }
        catch (Exception ex) { _statusText.Text = Tr.Format("Mgr.CacheClearFailed", RcloneUiError.Describe(ex, "mount-cache-clear")); }
        finally { _mountBusy = false; UpdateMountButtons(); }
    }

    private void BrowseDownloadDirectory_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Tr.F("Settings.PickDownloadDirectory") };
        if (dialog.ShowDialog(this) != true) return;
        if (_downloadDirectoryBox is not null) _downloadDirectoryBox.Text = dialog.FolderName;
    }

    // ---- Chrome and apply/OK, mirroring SettingsWindow's contract ----

    private TextBlock NewHeader(string text, Style style) => new() { Text = text, Style = style, Margin = new Thickness(0, 24, 0, 12) };

    private FrameworkElement NewLabeledRow(string label, FrameworkElement input, Style caption)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(new TextBlock { Text = label, Style = caption, Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(input);
        return panel;
    }

    private CheckBox NewCheckbox(string id, string text, bool isChecked)
    {
        var cb = new CheckBox { Content = text, Margin = new Thickness(0, 12, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        cb.SetValue(AutomationProperties.AutomationIdProperty, id);
        cb.IsChecked = isChecked;
        cb.Checked += MarkDirty;
        cb.Unchecked += MarkDirty;
        return cb;
    }

    private TextBox NewTextBox(string id, string text, double height = 32, bool multiline = false)
    {
        var tb = new TextBox { Text = text, Height = height, Padding = new Thickness(8, 6, 8, 6), VerticalContentAlignment = VerticalAlignment.Center, AcceptsReturn = multiline };
        tb.SetValue(AutomationProperties.AutomationIdProperty, id);
        tb.TextChanged += MarkDirty;
        return tb;
    }

    private ComboBox NewComboBox(string id, double width, int selectedIndex, string[] items)
    {
        var cb = new ComboBox { Width = width, HorizontalAlignment = HorizontalAlignment.Left };
        cb.SetValue(AutomationProperties.AutomationIdProperty, id);
        foreach (var item in items) cb.Items.Add(new ComboBoxItem { Content = item });
        cb.SelectedIndex = selectedIndex;
        cb.SelectionChanged += MarkDirty;
        return cb;
    }

    private Style SecondaryStyle() => (Style)Application.Current.Resources["SecondaryButtonStyle"];

    private Style DangerStyle() => (Style)Application.Current.Resources["DangerButtonStyle"];

    /// <summary>A titled card grouping related settings; the page reads as four short sections instead of one long stack.</summary>
    private StackPanel NewGroup(string title, Style section)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        panel.Children.Add(new TextBlock { Text = title, Style = section, Margin = new Thickness(0, 0, 0, 10) });
        return panel;
    }

    private static TextBlock Hint(string text, Style caption) => new()
    {
        Text = text,
        Style = caption,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 0)
    };

    private Button NewButton(string? id, string text, Style style, double minWidth)
    {
        var btn = new Button { Content = text, Style = style, MinWidth = minWidth, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 8) };
        if (id is not null) btn.SetValue(AutomationProperties.AutomationIdProperty, id);
        return btn;
    }

    private void MarkDirty(object sender, RoutedEventArgs e) => SetDirty(true);
    private void SetDirty(bool dirty) => DirtyLabel.Text = dirty ? Tr.F("Settings.Dirty") : "";

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private async Task<bool> ApplyAsync()
    {
        if (_applying) return false;
        _applying = true;
        try
        {
            var value = BuildSettings();
            await _apply(value);
            _initial = value;
            SetDirty(false);
            if (_cacheUsage is { } usage) _cacheText.Text = MountCacheInspector.Describe(usage, value.MountCacheMaxSizeBytes);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Tr.F("Settings.MessageTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally { _applying = false; }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e) => await ApplyAsync();

    private async void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (await ApplyAsync())
        {
            DialogResult = true;
            Close();
        }
    }

    private ApplicationSettings BuildSettings()
    {
        ApplicationSettings value = _initial;
        foreach (var cb in FindVisualChildren<CheckBox>(ContentHost))
        {
            if (cb.GetValue(AutomationProperties.AutomationIdProperty) is string id)
                value = id switch
                {
                    "SettingsCloudNotify" => value with { CloudNotifyOnCompletion = cb.IsChecked == true },
                    "SettingsCloudResumeOnStartup" => value with { CloudResumeOnStartup = cb.IsChecked == true },
                    _ => value
                };
        }
        foreach (var tb in FindVisualChildren<TextBox>(ContentHost))
            if (tb.GetValue(AutomationProperties.AutomationIdProperty) is string id) value = ApplyTextValue(value, id, tb.Text);
        foreach (var co in FindVisualChildren<ComboBox>(ContentHost))
            if (co.GetValue(AutomationProperties.AutomationIdProperty) is string id)
                value = id switch
                {
                    "SettingsCloudConflict" => value with { CloudUploadConflict = SettingsWindow.ConflictPolicy(co.SelectedIndex) },
                    "SettingsCloudAfterTransfer" => value with { CloudAfterTransfer = SettingsWindow.AfterTransferPolicy(co.SelectedIndex) },
                    _ => value
                };
        value = ApplyTransferWindow(value);
        var errors = ConfigurationValidator.Validate(value);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        return value;
    }

    private ApplicationSettings ApplyTransferWindow(ApplicationSettings value)
    {
        var start = FindText("SettingsCloudWindowStart")?.Trim() ?? "";
        var end = FindText("SettingsCloudWindowEnd")?.Trim() ?? "";
        if (start.Length == 0 && end.Length == 0) return value with { CloudTransferTimeWindow = null };
        var window = CloudTransferTimeWindow.Parse(start, end);
        if (window is null) throw new InvalidOperationException(Tr.F("Settings.TransferWindowFormat"));
        return value with { CloudTransferTimeWindow = window };
    }

    private string? FindText(string id)
    {
        foreach (var box in FindVisualChildren<TextBox>(ContentHost))
            if (box.GetValue(AutomationProperties.AutomationIdProperty) is string found && found == id) return box.Text;
        return null;
    }

    private ApplicationSettings ApplyTextValue(ApplicationSettings value, string id, string text)
    {
        try
        {
            return id switch
            {
                "SettingsCloudConcurrency" => int.TryParse(text, out var cloudCopies) ? value with { CloudMaxConcurrentTransfers = cloudCopies } : value,
                "SettingsCloudRetry" => int.TryParse(text, out var cloudRetries) ? value with { CloudRetryCount = cloudRetries } : value,
                "SettingsCloudDownloadDirectory" => value with { CloudDownloadDirectory = text.Trim() },
                "SettingsCloudUploadLimit" => value with { CloudUploadLimitBytesPerSecond = SettingsWindow.ParseLimit(text) },
                "SettingsCloudDownloadLimit" => value with { CloudDownloadLimitBytesPerSecond = SettingsWindow.ParseLimit(text) },
                "SettingsMountCacheLimit" => value with { MountCacheMaxSizeBytes = SettingsWindow.ParseLimit(text) },
                "SettingsCloudProxy" => value with { RcloneProxy = text.Trim() },
                _ => value
            };
        }
        catch { return value; }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) yield return t;
            foreach (var grand in FindVisualChildren<T>(child)) yield return grand;
        }
    }
}
