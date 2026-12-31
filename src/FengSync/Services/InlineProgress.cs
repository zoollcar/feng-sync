namespace FengSync.Services;

/// <summary>
/// An <see cref="IProgress{T}"/> that invokes its callback on the reporting thread. Used where the caller
/// already throttles its own updates and only needs a cheap delegate rather than <see cref="Progress{T}"/>'s
/// per-report capture and post to a synchronization context.
/// </summary>
internal sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}