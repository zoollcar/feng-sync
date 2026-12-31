using FengSync.Core;

namespace FengSync.Tests;

/// <summary>
/// Guards the directory-scan fast path in <see cref="LocalEndpoint"/>: one directory read per folder now
/// supplies every field, so the path composition and the excluded-entry rules that the old per-entry stat calls
/// used to hide behind have to be asserted directly.
/// </summary>
public sealed class LocalEndpointScanTests
{
    [Fact]
    public async Task Scan_keeps_root_and_nested_relative_paths_and_metadata()
    {
        var root = NewDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "a", "b", "deep"));
            await File.WriteAllTextAsync(Path.Combine(root, "top.txt"), "top");
            await File.WriteAllBytesAsync(Path.Combine(root, "a", "b", "nested.bin"), [1, 2, 3, 4, 5]);
            await File.WriteAllTextAsync(Path.Combine(root, "a", "b", "deep", "leaf.md"), "leaf");

            var endpoint = new LocalEndpoint(root);
            var entries = await endpoint.ScanAsync();

            Assert.Equal(
                ["a", "a/b", "a/b/deep", "a/b/deep/leaf.md", "a/b/nested.bin", "top.txt"],
                entries.Select(entry => entry.Path).OrderBy(path => path, StringComparer.Ordinal).ToArray());
            var nested = Assert.Single(entries, entry => entry.Path == "a/b/nested.bin");
            Assert.Equal(EntryKind.File, nested.Kind);
            Assert.Equal(5, nested.Fingerprint!.Size);
            var directory = Assert.Single(entries, entry => entry.Path == "a/b");
            Assert.Equal(EntryKind.Directory, directory.Kind);
            Assert.Null(directory.Fingerprint);

            var stat = await endpoint.StatAsync("a/b/nested.bin");
            Assert.Equal(nested.Fingerprint, stat!.Fingerprint);
            var directoryStat = await endpoint.StatAsync("a/b");
            Assert.Equal(EntryKind.Directory, directoryStat!.Kind);
            Assert.Null(await endpoint.StatAsync("a/b/missing.txt"));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task Scan_skips_internal_state_transfer_staging_hidden_and_system_entries()
    {
        var root = NewDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "docs"));
            await File.WriteAllTextAsync(Path.Combine(root, "docs", "visible.txt"), "v");
            await File.WriteAllTextAsync(Path.Combine(root, "docs", "upload.bin.fengsync.partial"), "staging");
            await File.WriteAllTextAsync(Path.Combine(root, "sync.fengdb"), "state");
            var hidden = Path.Combine(root, "docs", "hidden.txt");
            await File.WriteAllTextAsync(hidden, "h");
            File.SetAttributes(hidden, FileAttributes.Hidden);

            var entries = await new LocalEndpoint(root).ScanAsync();

            Assert.Equal(["docs", "docs/visible.txt"], entries.Select(entry => entry.Path).OrderBy(path => path, StringComparer.Ordinal).ToArray());
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task Scan_progress_is_time_throttled_not_one_report_per_entry()
    {
        var root = NewDirectory();
        try
        {
            Directory.CreateDirectory(root);
            var files = Enumerable.Range(0, 300).Select(i => Path.Combine(root, $"f{i:000}.txt")).ToArray();
            foreach (var file in files) await File.WriteAllTextAsync(file, "x");

            var reports = new List<ScanProgress>();
            var entries = await new LocalEndpoint(root).ScanAsync(new InlineProgress<ScanProgress>(reports.Add));

            Assert.Equal(files.Length, entries.Count);
            Assert.True(reports.Count < 50, $"Expected a throttled stream, got {reports.Count} reports for {files.Length} entries.");
            Assert.Equal(1, reports[0].ItemsScanned);
            Assert.False(reports[0].Completed);
            Assert.True(reports[^1].Completed);
            Assert.Equal(files.Length, reports[^1].ItemsScanned);
            Assert.Equal(entries[^1].Path, reports[^1].CurrentPath);
            // Counts must be monotonic — a coalesced stream still has to read as progress.
            Assert.True(reports.Zip(reports.Skip(1)).All(pair => pair.First.ItemsScanned <= pair.Second.ItemsScanned));
        }
        finally { TryDelete(root); }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private static string NewDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "FengSync-scan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(directory, recursive: true);
        }
        catch { }
    }
}