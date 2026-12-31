using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using FengSync.Core;
using FengSync.Services;
using Xunit;

namespace FengSync.UiTests;

/// <summary>
/// The UI-side helpers added for large plans, listings and long transfers: one-notification collection
/// replacement, and a progress stream that keeps the newest value per operation instead of queueing every
/// 128 KiB buffer on the dispatcher.
/// </summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class PerformanceHelpersTests
{
    [Fact]
    public void ReplaceAll_raises_a_single_reset_and_keeps_the_same_collection_instance()
    {
        var collection = new RangeObservableCollection<int> { 1, 2, 3 };
        var changes = new List<NotifyCollectionChangedEventArgs>();
        var properties = new List<string?>();
        collection.CollectionChanged += (_, args) => changes.Add(args);
        ((INotifyPropertyChanged)collection).PropertyChanged += (_, args) => properties.Add(args.PropertyName);

        collection.ReplaceAll([10, 20, 30, 40]);

        Assert.Equal([10, 20, 30, 40], collection);
        var change = Assert.Single(changes);
        Assert.Equal(NotifyCollectionChangedAction.Reset, change.Action);
        Assert.Contains(nameof(collection.Count), properties);
        Assert.Contains("Item[]", properties);
        Assert.DoesNotContain(properties, name => name == "Item");
    }

    [Fact]
    public void Coalescer_flushes_only_the_newest_report_per_operation()
    {
        RunSta(() =>
        {
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            var received = new List<TransferProgress>();
            using var coalescer = new TransferProgressCoalescer(received.Add, TimeSpan.FromMilliseconds(20));

            for (var i = 1; i <= 1000; i++)
                coalescer.Report(new TransferProgress(first, "big.bin", TransferStage.Transferring, i, 1000));
            coalescer.Report(new TransferProgress(second, "other.bin", TransferStage.Transferring, 7, 10));

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !(received.Any(p => p.OperationId == first && p.BytesCompleted == 1000)
                                                    && received.Any(p => p.OperationId == second && p.BytesCompleted == 7)))
                PumpOnce(TimeSpan.FromMilliseconds(20));

            Assert.Contains(received, progress => progress.OperationId == first && progress.BytesCompleted == 1000);
            Assert.Contains(received, progress => progress.OperationId == second && progress.BytesCompleted == 7);
            // A 1000-report burst may span several 20 ms ticks, but it must never approach one callback per report.
            Assert.True(received.Count < 100, $"Expected a coalesced stream, got {received.Count} callbacks.");
            Assert.DoesNotContain(received, progress => progress.OperationId == first && progress.BytesCompleted is > 0 and < 1000);
        });
    }

    private static void PumpOnce(TimeSpan wait)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = wait };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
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