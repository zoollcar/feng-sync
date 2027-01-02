using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FengSync.Core;
using FengSync.Views;
using Xunit;

namespace FengSync.UiTests;

/// <summary>
/// In-process behavior checks for the FengSync main window polish work: the row "more" menu button, the
/// sync-mode description, the select-all header, the pre-comparison filter card state, and the three-step
/// empty-state guide. The window is constructed headless; no dialog, endpoint, or rclone call is started.
/// </summary>
public sealed class MainWindowUiPolishBehaviorTests
{
    [Fact]
    public void Profile_row_more_button_is_a_real_button_that_opens_the_row_context_menu()
    {
        RunSta(() =>
        {
            EnsureApplicationResources();
            var window = new MainWindow();
            var listBox = FindById<ListBox>(window, "ProfileList");
            Assert.NotNull(listBox);
            var templateRoot = (FrameworkElement)listBox!.ItemTemplate.LoadContent();
            var button = FindById<Button>(templateRoot, "ProfileRowMoreButton");
            Assert.NotNull(button);
            Assert.NotNull(button!.ContextMenu);
            Assert.Equal(6, button.ContextMenu.Items.OfType<MenuItem>().Count());

            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.True(button.ContextMenu.IsOpen);
            Assert.Same(button, button.ContextMenu.PlacementTarget);
        });
    }

    [Fact]
    public void Sync_mode_description_follows_the_selection_and_mirror_mode_uses_the_warning_color()
    {
        string? twoWayDescription = null;
        string? mirrorDescription = null;
        Brush? mirrorForeground = null;
        RunSta(() =>
        {
            EnsureApplicationResources();
            var window = new MainWindow();
            var description = FindById<TextBlock>(window, "SyncModeDescription");
            Assert.NotNull(description);
            twoWayDescription = description!.Text;

            window.TestSyncModeIndex = 1;
            mirrorDescription = description.Text;
            mirrorForeground = description.Foreground;
        });

        Assert.Contains("合并", twoWayDescription);
        Assert.Contains("删除", mirrorDescription);
        Assert.Same((Brush)Application.Current.FindResource("WarningBrush"), mirrorForeground);
    }

    [Fact]
    public void Comparison_header_checkbox_selects_and_clears_all_selectable_rows()
    {
        CheckBox? header = null;
        ComparisonRow[] rows = [];
        RunSta(() =>
        {
            EnsureApplicationResources();
            var window = new MainWindow();
            var grid = FindById<DataGrid>(window, "Comparison");
            Assert.NotNull(grid);
            rows =
            [
                Row(OperationKind.CopyLeftToRight, selected: false),
                Row(OperationKind.CopyLeftToRight, selected: false),
                Row(OperationKind.CopyRightToLeft, selected: false),
            ];
            window.TestInstallRows(rows);
            header = (CheckBox)((DataGridCheckBoxColumn)grid!.Columns[0]).Header;
            Assert.NotNull(header);
            Assert.True(header!.IsEnabled);
            Assert.False(header.IsChecked == true);
        });

        Assert.All(rows, row => Assert.False(row.Selected));

        RunSta(() =>
        {
            EnsureApplicationResources();
            var window = new MainWindow();
            var grid = FindById<DataGrid>(window, "Comparison");
            window.TestInstallRows(rows);
            var header = (CheckBox)((DataGridCheckBoxColumn)grid!.Columns[0]).Header;
            header!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        });

        Assert.All(rows, row => Assert.True(row.Selected));

        RunSta(() =>
        {
            EnsureApplicationResources();
            var window = new MainWindow();
            var grid = FindById<DataGrid>(window, "Comparison");
            window.TestInstallRows(rows);
            var header = (CheckBox)((DataGridCheckBoxColumn)grid!.Columns[0]).Header;
            header!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        });

        Assert.All(rows, row => Assert.False(row.Selected));
    }

    [Fact]
    public void Summary_filter_cards_are_disabled_before_a_comparison_and_enabled_after_rows_exist()
    {
        RunSta(() =>
        {
            EnsureApplicationResources();
            var window = new MainWindow();
            foreach (var id in new[] { "UploadFilterButton", "DownloadFilterButton", "DeleteFilterButton", "ConflictFilterButton" })
                Assert.False(FindById<Button>(window, id)!.IsEnabled, id);
            Assert.True(FindById<Button>(window, "ChangeSummaryTotal")!.IsEnabled);
            Assert.Equal("—", FindById<TextBlock>(window, "UploadSizeSummary")!.Text);
            Assert.Equal("—", FindById<TextBlock>(window, "DownloadSizeSummary")!.Text);
            Assert.Equal("—", FindById<TextBlock>(window, "DeleteSizeSummary")!.Text);
            Assert.Equal("—", FindById<TextBlock>(window, "ConflictSizeSummary")!.Text);
            Assert.Equal("—", FindById<TextBlock>(window, "TotalSizeSummary")!.Text);

            window.TestInstallRows([Row(OperationKind.CopyLeftToRight, selected: true)]);
            foreach (var id in new[] { "UploadFilterButton", "DownloadFilterButton", "DeleteFilterButton", "ConflictFilterButton" })
                Assert.True(FindById<Button>(window, id)!.IsEnabled, id);
        });
    }

    [Fact]
    public void Empty_state_presents_three_steps_and_advances_as_endpoints_fill()
    {
        RunSta(() =>
        {
            EnsureApplicationResources();
            var window = new MainWindow();
            var emptyState = FindById<StackPanel>(window, "ComparisonEmptyState");
            Assert.NotNull(emptyState);
            Assert.True(emptyState!.IsHitTestVisible);
            Assert.True(FindById<Button>(window, "PickLeftLocalEmpty") is not null);
            Assert.True(FindById<Button>(window, "PickLeftCloudEmpty") is not null);
            Assert.True(FindById<Button>(window, "PickRightLocalEmpty") is not null);
            Assert.True(FindById<Button>(window, "PickRightCloudEmpty") is not null);
            var compareEmpty = FindById<Button>(window, "CompareEmptyButton");
            Assert.NotNull(compareEmpty);
            Assert.False(compareEmpty!.IsEnabled);

            var left = FindById<TextBox>(window, "LeftPath")!;
            left.Text = @"C:\left";
            window.TestInstallRows([]);
            Assert.True(FindById<FrameworkElement>(window, "StepOneCheck")!.Visibility == Visibility.Visible);
            Assert.True(FindById<TextBlock>(window, "StepTwoTitle")!.Visibility == Visibility.Visible);

            var right = FindById<TextBox>(window, "RightPath")!;
            right.Text = @"D:\right";
            window.TestInstallRows([]);
            Assert.True(compareEmpty.IsEnabled);
        });
    }

    [Fact]
    public void Status_bar_shows_selected_count_out_of_total()
    {
        ComparisonRow[] rows = [];
        string? label = null;
        RunSta(() =>
        {
            EnsureApplicationResources();
            var window = new MainWindow();
            rows =
            [
                Row(OperationKind.CopyLeftToRight, selected: true),
                Row(OperationKind.CopyLeftToRight, selected: false),
            ];
            window.TestInstallRows(rows);
            label = FindById<TextBlock>(window, "SelectedLabel")!.Text;
        });

        Assert.Equal("1 / 2", label);
    }

    private static ComparisonRow Row(OperationKind kind, bool selected) =>
        new(new SyncOperation("docs/file.txt", kind, "test reason", selected), null, null);

    private static T? FindById<T>(DependencyObject root, string automationId) where T : DependencyObject
    {
        foreach (var raw in LogicalTreeHelper.GetChildren(root))
        {
            if (raw is not DependencyObject child) continue;
            var autoId = AutomationProperties.GetAutomationId(child);
            var name = (child as FrameworkElement)?.Name;
            if ((autoId == automationId || name == automationId) && child is T match) return match;
            var nested = FindById<T>(child, automationId);
            if (nested is not null) return nested;
        }
        return null;
    }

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
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
