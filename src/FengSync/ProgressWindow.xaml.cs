using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using FengSync.Core;
using FengSync.Localization;
using FengSync.Services;
using FluentIconSymbol = FluentIcons.Common.Icon;
using Microsoft.Win32;

namespace FengSync;

public partial class ProgressWindow : Window
{
    private readonly RangeObservableCollection<ProgressOperationRow> _rows = [];
    private readonly Dictionary<Guid, ProgressOperationRow> _rowsById = [];
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _refreshTimer;
    private int _total;
    private int _copyTotal;
    private long _copyTotalBytes;
    private long _speedSampleBytes;
    private TimeSpan _speedSampleElapsed;
    private double _bytesPerSecond;
    private SyncRunResult? _result;
    private bool _cancelled;
    private string? _completionSummary;
    private IReadOnlyList<SyncOperation> _originalOperations = [];
    private Func<SyncPlan, Task<SyncRunResult>>? _retry;

    public ProgressWindow(IReadOnlyList<SyncOperation> operations, bool autoClose)
    {
        InitializeComponent();
        AutoClose.IsChecked = autoClose;
        OperationResults.ItemsSource = _rows;
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _refreshTimer.Tick += (_, _) => UpdateVisualCounters(updateLiveSummary: false);
        Closed += (_, _) => _refreshTimer.Stop();
        BeginRun(operations);
    }

    private void BeginRun(IReadOnlyList<SyncOperation> operations)
    {
        _rowsById.Clear();
        var rows = new List<ProgressOperationRow>();
        foreach (var operation in operations.Where(IsExecutable))
        {
            var row = new ProgressOperationRow(operation);
            rows.Add(row);
            _rowsById.Add(operation.OperationId, row);
        }
        // One reset notification instead of one per operation: a retry or a large plan used to make the
        // bound grid process every row twice.
        _rows.ReplaceAll(rows);
        _total = _rows.Count;
        _copyTotal = _rows.Count(x => x.IsCopy);
        _copyTotalBytes = 0;
        FileProgress.Maximum = Math.Max(1, _total);
        FileProgress.Value = 0;
        BytesGraph.Maximum = Math.Max(1, _copyTotal);
        BytesGraph.Value = 0;
        Counter.Text = $"0 / {_total}";
        BytesText.Text = _copyTotal == 0 ? Tr.F("Progress.NoTransfers") : Tr.Format("Progress.FilesDoneInitial", _copyTotal);
        SpeedText.Text = Tr.F("Progress.WaitingTransfer");
        _clock.Restart();
        _speedSampleBytes = 0;
        _speedSampleElapsed = TimeSpan.Zero;
        _bytesPerSecond = 0;
        _result = null;
        _refreshTimer.Start();
    }

    private static bool IsExecutable(SyncOperation operation) => operation.Selected && !operation.IsConflict;

    public void ShowInitialization(string phase, string detail)
    {
        StateTitle.Text = Tr.F("Progress.Initializing");
        StateDescription.Text = $"{phase} · {detail}";
        CurrentFile.Text = detail;
        FileProgress.IsIndeterminate = true;
        SpeedText.Text = Tr.F("Progress.Preparing");
    }

    public void BeginTransfers(int concurrency)
    {
        FileProgress.IsIndeterminate = false;
        StateTitle.Text = Tr.F("Progress.Syncing");
        CurrentFile.Text = Tr.F("Progress.WaitingForTask");
        UpdateVisualCounters(updateLiveSummary: true);
    }

    public void Report(TransferProgress progress)
    {
        if (!string.Equals(CurrentFile.Text, progress.Path, StringComparison.Ordinal)) CurrentFile.Text = progress.Path;
        if (!_rowsById.TryGetValue(progress.OperationId, out var row)) return;
        row.Update(progress);
        UpdateVisualCounters(updateLiveSummary: true);
    }

    /// <summary>
    /// Refreshes the aggregate counters in one walk over the rows. Every progress tick asks for these, so
    /// six separate Count/Sum passes over a large plan are paid per tick; folding them together also lets
    /// the live summary share the same walk.
    /// </summary>
    private void UpdateVisualCounters(bool updateLiveSummary)
    {
        var completed = 0; var executing = 0; var completedCopies = 0;
        var failed = 0; var waiting = 0;
        long bytes = 0; long totalCopyBytes = 0;
        foreach (var row in _rows)
        {
            if (row.IsTerminal) completed++;
            if (row.IsExecuting) executing++;
            if (row.Stage == TransferStage.Failed) failed++;
            if (row.Stage == TransferStage.Pending) waiting++;
            if (!row.IsCopy) continue;
            bytes += row.BytesCompleted;
            totalCopyBytes += row.TotalBytes;
            if (row.Stage == TransferStage.Committed) completedCopies++;
        }
        _copyTotalBytes = Math.Max(_copyTotalBytes, totalCopyBytes);
        FileProgress.Value = Math.Min(completed, _total);
        Counter.Text = $"{completed} / {_total}";
        BytesGraph.Value = Math.Min(completedCopies, _copyTotal);
        BytesText.Text = Tr.Format("Progress.FilesDone", completedCopies, _copyTotal, FormatBytes(bytes), FormatBytes(_copyTotalBytes));
        var elapsed = _clock.Elapsed;
        if (elapsed - _speedSampleElapsed >= TimeSpan.FromMilliseconds(250))
        {
            _bytesPerSecond = Math.Max(0, bytes - _speedSampleBytes) / Math.Max(.001, (elapsed - _speedSampleElapsed).TotalSeconds);
            _speedSampleBytes = bytes;
            _speedSampleElapsed = elapsed;
        }
        var remaining = _bytesPerSecond > 0 && _copyTotalBytes > bytes ? TimeSpan.FromSeconds((_copyTotalBytes - bytes) / _bytesPerSecond) : (TimeSpan?)null;
        // The two timestamps are arguments, never holes in the format string, so a clock can never be
        // read as one. They are pre-formatted with the invariant mm:ss pattern.
        SpeedText.Text = Tr.Format("Progress.SpeedLine", FormatBytes((long)_bytesPerSecond), executing, $"{elapsed:mm\\:ss}")
            + (remaining is { } eta ? Tr.Format("Progress.EtaSuffix", $"{eta:mm\\:ss}") : "");
        if (_result is null && _total > 0 && completed == _total) StateTitle.Text = Tr.F("Progress.FinishingSync");
        if (updateLiveSummary)
            StateDescription.Text = Tr.Format("Progress.LiveSummary", completed, executing, waiting, failed);
    }

    public void SetRetry(IReadOnlyList<SyncOperation> originalOperations, Func<SyncPlan, Task<SyncRunResult>> retry)
        => (_originalOperations, _retry) = (originalOperations, retry);

    public void Complete(SyncRunResult result, string text, bool cancelled = false)
    {
        _refreshTimer.Stop();
        FileProgress.IsIndeterminate = false;
        _result = result;
        _cancelled = cancelled;
        _completionSummary = text;
        foreach (var item in result.Operations)
            if (_rowsById.TryGetValue(item.OperationId, out var row)) row.Complete(item);

        foreach (var row in _rows.Where(x => !x.IsTerminal))
            row.ForceTerminal(cancelled ? TransferStage.Cancelled : TransferStage.Failed,
                cancelled ? Tr.F("Progress.CancelledReason") : Tr.F("Progress.SkippedReason"));

        var transferred = _rows.Where(x => x.IsCopy).Sum(x => x.BytesCompleted);
        if (_bytesPerSecond == 0 && transferred > 0)
            _bytesPerSecond = transferred / Math.Max(.001, _clock.Elapsed.TotalSeconds);
        UpdateVisualCounters(updateLiveSummary: false);
        var outcome = RunResultPresentation.OutcomeOf(result, cancelled);
        (StateIcon.Icon, StateIcon.Foreground, StateTitle.Text) = outcome switch
        {
            RunDisplayOutcome.Succeeded => (FluentIconSymbol.CheckmarkCircle, (System.Windows.Media.Brush)FindResource("SuccessBrush"), Tr.F("Progress.DoneSucceeded")),
            RunDisplayOutcome.PartialSuccess => (FluentIconSymbol.Warning, (System.Windows.Media.Brush)FindResource("WarningBrush"), Tr.F("Progress.DonePartial")),
            RunDisplayOutcome.Cancelled => (FluentIconSymbol.DismissCircle, (System.Windows.Media.Brush)FindResource("WarningBrush"), Tr.F("Progress.DoneCancelled")),
            _ => (FluentIconSymbol.ErrorCircle, (System.Windows.Media.Brush)FindResource("DangerBrush"), Tr.F("Progress.DoneFailed"))
        };
        StateDescription.Text = text;
        CloseButton.IsEnabled = true;
        SaveLogButton.IsEnabled = true;
        RetryButton.IsEnabled = _retry is not null && RunResultPresentation.BuildRetryPlan(result, _originalOperations).Operations.Count > 0;
        if (outcome == RunDisplayOutcome.Succeeded && AutoClose.IsChecked == true) Close();
    }

    public void Complete(bool success, string text)
    {
        var synthetic = new SyncRunResult(Guid.NewGuid(), []);
        Complete(synthetic with { Operations = success ? [] : [new(Guid.NewGuid(), "", OperationKind.Blocked, TransferStage.Failed, Error: text)] }, text);
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (_result is null || _retry is null) return;
        var plan = RunResultPresentation.BuildRetryPlan(_result, _originalOperations);
        if (plan.Operations.Count == 0) return;
        RetryButton.IsEnabled = false;
        BeginRun(plan.Operations);
        StateTitle.Text = Tr.F("Progress.RetryingTitle");
        StateDescription.Text = Tr.Format("Progress.RetryingCount", plan.Operations.Count);
        try { Complete(await _retry(plan), Tr.F("Progress.RetryFinished")); }
        catch (OperationCanceledException) { Complete(new SyncRunResult(Guid.NewGuid(), []), Tr.F("Progress.RetryCancelled"), cancelled: true); }
        catch (Exception ex) { Complete(new SyncRunResult(Guid.NewGuid(), [new(Guid.NewGuid(), "", OperationKind.Blocked, TransferStage.Failed, Error: RcloneUiError.Describe(ex, "retry-failed-items"))]), Tr.F("Progress.RetryFailed")); }
    }

    private async void SaveLog_Click(object sender, RoutedEventArgs e)
    {
        if (_result is null) return;
        var dialog = new SaveFileDialog { Filter = "Text log (*.log)|*.log|Text file (*.txt)|*.txt", FileName = $"fengsync-run-{_result.RunId:N}.log" };
        if (dialog.ShowDialog(this) != true) return;
        await File.WriteAllTextAsync(dialog.FileName, RunResultPresentation.ToLog(_result, _cancelled, _completionSummary));
        StateDescription.Text = Tr.Format("Progress.LogSaved", dialog.FileName);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private static string FormatBytes(long bytes) => bytes < 1024 ? $"{bytes:N0} B" : bytes < 1024 * 1024 ? $"{bytes / 1024d:N1} KB" : bytes < 1024L * 1024 * 1024 ? $"{bytes / 1024d / 1024:N1} MB" : $"{bytes / 1024d / 1024 / 1024:N2} GB";
}

public sealed class ProgressOperationRow : INotifyPropertyChanged
{
    public ProgressOperationRow(SyncOperation operation)
        => (OperationId, Path, Kind, IsCopy) = (operation.OperationId, operation.Path, operation.Kind, operation.Kind is OperationKind.CopyLeftToRight or OperationKind.CopyRightToLeft);

    public Guid OperationId { get; }
    public string Path { get; }
    public OperationKind Kind { get; }
    public string KindText => Kind switch
    {
        OperationKind.CopyLeftToRight => Tr.F("Progress.KindCopyToRight"),
        OperationKind.CopyRightToLeft => Tr.F("Progress.KindCopyToLeft"),
        OperationKind.DeleteLeft => Tr.F("Progress.KindDeleteLeft"),
        OperationKind.DeleteRight => Tr.F("Progress.KindDeleteRight"),
        OperationKind.CreateLeftDirectory => Tr.F("Progress.KindCreateLeftDir"),
        OperationKind.CreateRightDirectory => Tr.F("Progress.KindCreateRightDir"),
        OperationKind.Move => Tr.F("Progress.KindMove"),
        OperationKind.MoveConflict => Tr.F("Progress.KindMoveConflict"),
        OperationKind.Conflict => Tr.F("Progress.KindConflict"),
        OperationKind.Blocked => Tr.F("Progress.KindBlocked"),
        _ => Kind.ToString()
    };
    public bool IsCopy { get; }
    public TransferStage Stage { get; private set; } = TransferStage.Pending;
    public string StageText => Stage switch
    {
        TransferStage.Pending => Tr.F("Progress.StagePending"), TransferStage.Preparing => Tr.F("Progress.StagePreparing"), TransferStage.Transferring => Tr.F("Progress.StageTransferring"),
        TransferStage.Verifying => Tr.F("Progress.StageVerifying"), TransferStage.Deleting => Tr.F("Progress.StageDeleting"), TransferStage.Committed => Tr.F("Progress.StageCommitted"),
        TransferStage.Failed => Tr.F("Progress.StageFailed"), TransferStage.Cancelled => Tr.F("Progress.StageCancelled"), _ => Stage.ToString()
    };
    public string? Error { get; private set; }
    public long BytesCompleted { get; private set; }
    public long TotalBytes { get; private set; }
    public bool IsTerminal => Stage is TransferStage.Committed or TransferStage.Failed or TransferStage.Cancelled;
    public bool IsExecuting => Stage is TransferStage.Preparing or TransferStage.Transferring or TransferStage.Verifying or TransferStage.Deleting;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update(TransferProgress progress)
    {
        var stageChanged = Stage != progress.Stage;
        Stage = progress.Stage;
        var bytes = Math.Max(BytesCompleted, progress.BytesCompleted);
        var bytesChanged = bytes != BytesCompleted;
        BytesCompleted = bytes;
        var total = Math.Max(TotalBytes, progress.TotalBytes);
        var totalChanged = total != TotalBytes;
        TotalBytes = total;
        var error = progress.Stage == TransferStage.Failed ? Summarize(progress.Error) : Error;
        var errorChanged = error != Error;
        Error = error;
        if (stageChanged)
            Notify(nameof(Stage), nameof(StageText), nameof(IsTerminal), nameof(IsExecuting));
        if (bytesChanged) Notify(nameof(BytesCompleted));
        if (totalChanged) Notify(nameof(TotalBytes));
        if (errorChanged) Notify(nameof(Error));
    }

    public void Complete(OperationRunResult result)
    {
        Stage = result.Stage;
        BytesCompleted = Math.Max(BytesCompleted, result.BytesTransferred);
        Error = result.Stage == TransferStage.Failed ? Summarize(result.Error) : null;
        Notify(nameof(Stage), nameof(StageText), nameof(BytesCompleted), nameof(Error), nameof(IsTerminal), nameof(IsExecuting));
    }

    public void ForceTerminal(TransferStage stage, string error)
    {
        Stage = stage;
        Error = error;
        Notify(nameof(Stage), nameof(StageText), nameof(Error), nameof(IsTerminal), nameof(IsExecuting));
    }

    private static string? Summarize(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return error;
        var firstLine = error.Replace("\r", "").Split('\n')[0].Trim();
        return firstLine.Length <= 180 ? firstLine : firstLine[..177] + "…";
    }
    private void Notify(params string[] names) { foreach (var name in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }
}
