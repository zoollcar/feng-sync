using System.Windows.Threading;
using FengSync.Core;

namespace FengSync.Services;

/// <summary>
/// Rate-limits the transfer progress stream that reaches the progress window.
/// <para>
/// A local file copy reports once per 128 KiB buffer, and a straight <see cref="Progress{T}"/> posts every
/// one of those to the UI thread — a 10 GB copy queues roughly 80,000 dispatcher callbacks, each updating a
/// bound row and rescanning the whole operation list. This adapter keeps only the newest report per
/// operation and flushes them on a dispatcher timer (12–13 times a second by default), so the window sees
/// the same end state with a bounded amount of UI work. Terminal rows are not delayed by more than one tick,
/// and <see cref="ProgressWindow.Complete"/> still applies the authoritative final result.
/// </para>
/// </summary>
public sealed class TransferProgressCoalescer : IProgress<TransferProgress>, IDisposable
{
    private readonly Action<TransferProgress> _sink;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<Guid, TransferProgress> _pending = [];
    private readonly object _gate = new();
    private bool _running;
    private bool _startQueued;

    public TransferProgressCoalescer(Action<TransferProgress> sink, TimeSpan? interval = null, Dispatcher? dispatcher = null)
    {
        _sink = sink;
        _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = interval ?? TimeSpan.FromMilliseconds(80) };
        _timer.Tick += (_, _) => Flush();
    }

    public void Report(TransferProgress value)
    {
        var schedule = false;
        lock (_gate)
        {
            _pending[value.OperationId] = value;
            if (!_running && !_startQueued) { _startQueued = true; schedule = true; }
        }
        if (schedule) _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(EnsureTimerRunning));
    }

    private void EnsureTimerRunning()
    {
        lock (_gate)
        {
            _startQueued = false;
            if (_running || _pending.Count == 0) return;
            _running = true;
        }
        _timer.Start();
    }

    private void Flush()
    {
        List<TransferProgress> batch;
        lock (_gate)
        {
            if (_pending.Count == 0)
            {
                _running = false;
                _timer.Stop();
                return;
            }
            batch = [.. _pending.Values];
            _pending.Clear();
        }
        foreach (var item in batch) _sink(item);
        lock (_gate)
        {
            if (_pending.Count != 0) return;
            _running = false;
            _timer.Stop();
        }
    }

    public void Dispose()
    {
        lock (_gate) { _pending.Clear(); _running = false; _startQueued = false; }
        _timer.Stop();
    }
}