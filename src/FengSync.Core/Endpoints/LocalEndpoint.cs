using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using FengSync.Core.Diagnostics;
using FengSync.Core.Scanning;

namespace FengSync.Core;
public sealed class LocalEndpoint(string root) : IEndpoint, IEndpointStateStorage, IStagedPublishEndpoint
{
    // Same set the previous Directory.EnumerateFileSystemEntries(root, "*", AllDirectories) call skipped:
    // its default EnumerationOptions ignores Hidden and System entries at the enumerator. Reparse points are
    // skipped here too, which additionally stops a junction from walking the scan outside the endpoint's root.
    // The callback below keeps its own System/ReparsePoint guard so the rule does not depend on the options.
    // The win is in EnumerateScan: FileSystemEnumerable hands us attributes, length and write time from the
    // directory scan itself, so a scan costs one directory read per folder instead of three stat calls per
    // entry (GetAttributes + FileInfo.Length + File.GetLastWriteTimeUtc).
    private static readonly EnumerationOptions ScanEnumeration = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = false,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false
    };

    private const int ProgressIntervalMs = 100;

    public string Root { get; } = Path.GetFullPath(root);
    public EndpointProfile Profile { get; } = new(Guid.NewGuid(), EndpointType.Local, Path.GetFullPath(root), Identity: Path.GetFullPath(root));
    // Local scans currently do not capture a platform file ID. Do not advertise
    // stable IDs until that metadata is actually included in EntrySnapshot.
    public EndpointCapabilities Capabilities { get; } = new(false, true, true, TimeSpan.Zero,
        new(MoveEvidenceCapabilities.SizeAndTime, EndpointMoveExecution.NativeRename, EndpointMoveExecution.NativeRename),
        new(false, System.Text.NormalizationForm.FormC));

    private IEnumerable<EntrySnapshot> EnumerateScan()
    {
        var rootPath = Root;
        var prefix = rootPath.EndsWith(Path.DirectorySeparatorChar) ? rootPath : rootPath + Path.DirectorySeparatorChar;
        var separator = Path.DirectorySeparatorChar.ToString();
        var enumerable = new FileSystemEnumerable<EntrySnapshot?>(rootPath, (ref FileSystemEntry entry) =>
        {
            var attributes = entry.Attributes;
            if ((attributes & (FileAttributes.System | FileAttributes.ReparsePoint)) != 0) return null;
            var directory = entry.Directory;
            string relative;
            if (directory.StartsWith(prefix.AsSpan(), StringComparison.Ordinal))
            {
                // FileSystemEntry.Directory excludes the trailing separator, so it is inserted back here:
                // root-level entries have an empty relative directory and no leading slash.
                var relativeDirectory = directory[prefix.Length..];
                relative = relativeDirectory.IsEmpty
                    ? entry.FileName.ToString()
                    : string.Concat(relativeDirectory, separator.AsSpan(), entry.FileName);
            }
            else
                relative = Path.GetRelativePath(rootPath, entry.ToFullPath());
            relative = relative.Replace('\\', '/');
            if (SyncInternalPaths.IsExcludedFromScan(relative)) return null;
            return (attributes & FileAttributes.Directory) != 0
                ? new EntrySnapshot(relative, EntryKind.Directory, null)
                : new EntrySnapshot(relative, EntryKind.File, new Fingerprint(entry.Length, entry.LastWriteTimeUtc, null));
        }, ScanEnumeration);
        foreach (var entry in enumerable)
            if (entry is not null) yield return entry;
    }

    public IEnumerable<EntrySnapshot> Scan()
    {
        if (!Directory.Exists(Root)) throw new DirectoryNotFoundException(Root);
        SyncRunMetricsHub.Current.IncrementDirectoryScan();
        foreach (var snapshot in EnumerateScan())
        {
            SyncRunMetricsHub.Current.AddEntriesEnumerated(1);
            yield return snapshot;
        }
    }
    public string PhysicalPath(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
    public Task<IReadOnlyList<EntrySnapshot>> ScanAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<EntrySnapshot>>(Scan().ToList());
    public async IAsyncEnumerable<EntrySnapshot> ScanEntriesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(Root)) throw new DirectoryNotFoundException(Root);
        var channel = Channel.CreateBounded<EntrySnapshot>(new BoundedChannelOptions(256)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        using var producerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var producer = Task.Run(async () =>
        {
            try
            {
                foreach (var entry in Scan())
                    await channel.Writer.WriteAsync(entry, producerCancellation.Token).ConfigureAwait(false);
                channel.Writer.TryComplete();
            }
            catch (Exception ex) { channel.Writer.TryComplete(ex); }
        }, CancellationToken.None);
        try
        {
            await foreach (var entry in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                yield return entry;
        }
        finally
        {
            producerCancellation.Cancel();
            try { await producer.ConfigureAwait(false); }
            catch (OperationCanceledException) when (producerCancellation.IsCancellationRequested) { }
        }
    }
    public Task<IReadOnlyList<EntrySnapshot>> ScanAsync(IProgress<ScanProgress> progress, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(Root)) throw new DirectoryNotFoundException(Root);
        return Task.Run<IReadOnlyList<EntrySnapshot>>(() =>
        {
            var entries = new List<EntrySnapshot>();
            SyncRunMetricsHub.Current.IncrementDirectoryScan();
            var lastReport = Environment.TickCount64;
            // Time-based progress: on a fast local disk a fixed "every 25 entries" cadence queues thousands of
            // dispatcher callbacks for one scan, which is far more expensive on the UI thread than the scan is
            // on the worker. Ten updates a second is more than a status line can show anyway.
            foreach (var entry in EnumerateScan())
            {
                cancellationToken.ThrowIfCancellationRequested();
                entries.Add(entry);
                SyncRunMetricsHub.Current.AddEntriesEnumerated(1);
                var now = Environment.TickCount64;
                if (entries.Count == 1 || now - lastReport >= ProgressIntervalMs)
                {
                    lastReport = now;
                    progress.Report(new(entries.Count, entry.Path));
                }
            }
            progress.Report(new(entries.Count, entries.Count > 0 ? entries[^1].Path : null, true));
            return entries;
        }, cancellationToken);
    }
    public Task<EntrySnapshot?> StatAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        SyncRunMetricsHub.Current.IncrementStatCall();
        var physical = PhysicalPath(relativePath);
        var info = new FileInfo(physical);
        // Exists fills the FileInfo cache with the same stat that Length and LastWriteTimeUtc need, so an
        // existing file costs one syscall rather than the File.Exists + FileInfo pair.
        if (info.Exists)
        {
            return Task.FromResult<EntrySnapshot?>(new(relativePath, EntryKind.File, new(info.Length, info.LastWriteTimeUtc, null)));
        }
        if (Directory.Exists(physical))
        {
            return Task.FromResult<EntrySnapshot?>(new(relativePath, EntryKind.Directory, null));
        }
        return Task.FromResult<EntrySnapshot?>(null);
    }
    public Task<IReadOnlyList<TransferTemporaryFile>> ListTransferTemporaryFilesAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(Root)) return Task.FromResult<IReadOnlyList<TransferTemporaryFile>>([]);
        var files = new List<TransferTemporaryFile>();
        foreach (var file in Directory.EnumerateFiles(Root, "*.partial", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(Root, file).Replace('\\', '/');
            if (!SyncInternalPaths.TryGetTransferTemporaryOriginalPath(relative, out var original)) continue;
            // Enumeration and this read are not atomic: a concurrent transfer copying into the same
            // root can publish (rename away) or discard its own staging file in between. A staging
            // file that is already gone has nothing left to resume, so it is simply not a candidate —
            // letting the exception escape here would fail an unrelated, perfectly healthy transfer.
            try
            {
                var info = new FileInfo(file);
                files.Add(new(relative, original, info.Length, info.LastWriteTimeUtc));
            }
            catch (IOException) { }
        }
        return Task.FromResult<IReadOnlyList<TransferTemporaryFile>>(files);
    }
    public async Task CopyToAsync(string relativePath, IEndpoint target, string temporaryPath, CancellationToken cancellationToken = default)
    {
        if (target is not LocalEndpoint localTarget) throw new NotSupportedException("本地端点需要通过统一端点执行器传输到远程端点。");
        var source = PhysicalPath(relativePath); var destination = localTarget.PhysicalPath(temporaryPath); Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await using var input = File.OpenRead(source); await using var output = File.Create(destination); await input.CopyToAsync(output, cancellationToken);
    }
    public Task MoveAsync(string from, string to, CancellationToken cancellationToken = default)
    { var target = PhysicalPath(to); if (File.Exists(target) || Directory.Exists(target)) throw new IOException($"移动目标已存在：{to}"); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Move(PhysicalPath(from), target, false); return Task.CompletedTask; }
    public Task MoveDirectoryAsync(string from, string to, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = PhysicalPath(from);
        var target = PhysicalPath(to);
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException(source);
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException($"移动目标已存在：{to}");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Directory.Move(source, target);
        return Task.CompletedTask;
    }
    public Task PublishStagedAsync(string temporaryPath, string destinationPath, bool overwrite, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = PhysicalPath(temporaryPath);
        var target = PhysicalPath(destinationPath);
        if (Directory.Exists(target)) throw new IOException($"复制目标是目录：{destinationPath}");
        if (!overwrite && File.Exists(target)) throw new IOException($"复制目标在比较后出现：{destinationPath}");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(source, target, overwrite);
        return Task.CompletedTask;
    }
    public Task DeleteAsync(string relativePath, bool directory, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = PhysicalPath(relativePath);
        // The comparison snapshot already established the target kind. Delete
        // directly without enumerating a directory first; absence is success.
        if (directory)
        {
            try { Directory.Delete(path); }
            catch (DirectoryNotFoundException) { }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 145)
            {
                // A deselected child intentionally keeps the directory alive.
                // Treat that as a no-op without listing the directory contents.
            }
        }
        else File.Delete(path);
        return Task.CompletedTask;
    }
    public Task CreateDirectoryAsync(string relativePath, CancellationToken cancellationToken = default) { Directory.CreateDirectory(PhysicalPath(relativePath)); return Task.CompletedTask; }
    public Task<string?> DownloadStateAsync(string relativePath, string localDirectory, CancellationToken cancellationToken = default)
    {
        var source = PhysicalPath(relativePath); if (!File.Exists(source)) return Task.FromResult<string?>(null);
        Directory.CreateDirectory(localDirectory); var copy = Path.Combine(localDirectory, Guid.NewGuid().ToString("N") + ".db");
        File.Copy(source, copy); return Task.FromResult<string?>(copy);
    }
    public Task UploadAndPublishStateAsync(string localPath, string temporaryRelativePath, CancellationToken cancellationToken = default)
    {
        var temporary = PhysicalPath(temporaryRelativePath); Directory.CreateDirectory(Path.GetDirectoryName(temporary)!);
        File.Copy(localPath, temporary, true); File.Move(temporary, PhysicalPath(SyncInternalPaths.StateDatabase), true); return Task.CompletedTask;
    }
}
