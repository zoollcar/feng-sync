namespace FengSync.Core.Configuration;

public static class ConfigurationValidator
{
    public static IReadOnlyList<string> Validate(ApplicationSettings settings)
    {
        var errors = new List<string>();
        if (settings.DefaultMaxConcurrentCopies is < 1 or > 64) errors.Add("默认并发数必须介于 1 和 64 之间。");
        if (settings.DefaultResumeMinimumBytes is < 0 or > 1L << 50) errors.Add("续传最小文件大小必须介于 0 和 1 PB 之间（0 表示所有文件都续传）。");
        if (settings.DefaultTimeToleranceSeconds is < 0 or > 86400) errors.Add("默认时间容差必须介于 0 和 86400 秒之间。");
        if (settings.DefaultVersioning.KeepDays < 1) errors.Add("版本保留天数必须至少为 1 天。");
        if (settings.LogRetentionDays is < 1 or > 3650) errors.Add("日志保留天数必须介于 1 和 3650 天之间。");
        if (settings.NetworkRetryCount is < 0 or > 20) errors.Add("网络重试次数必须介于 0 和 20 之间。");
        if (settings.CloudMaxConcurrentTransfers is < 1 or > 16) errors.Add("云盘同时传输数必须介于 1 和 16 之间。");
        if (settings.CloudRetryCount is < 0 or > 10) errors.Add("云盘自动重试次数必须介于 0 和 10 之间。");
        if (!Enum.IsDefined(settings.CloudBrowserView)) errors.Add("文件视图设置无效。");
        // Without this an out-of-range number read back from the file would reach the resource lookup, and
        // a ResourceManager that cannot find a culture falls back to the neutral one — so a corrupt value
        // would quietly paint the app in the wrong language rather than being rejected.
        if (!Enum.IsDefined(settings.Language)) errors.Add("界面语言设置无效。");
        if (settings.CloudUploadLimitBytesPerSecond is < 0 or > 1L << 50) errors.Add("云盘上传限速必须介于 0 和 1 PB/s 之间（0 表示不限速）。");
        if (settings.CloudDownloadLimitBytesPerSecond is < 0 or > 1L << 50) errors.Add("云盘下载限速必须介于 0 和 1 PB/s 之间（0 表示不限速）。");
        // Two equal ends would read as "the whole day" to CloudTransferTimeWindow.Contains, which is never
        // what someone typing 09:00–09:00 means; refusing it here keeps the queue from silently never parking.
        if (settings.CloudTransferTimeWindow is { } window && window.Start == window.End)
            errors.Add("传输时段的开始与结束不能相同，否则将变成全天可传输。");
        if (!Enum.IsDefined(settings.CloudAfterTransfer)) errors.Add("传输完成后动作设置无效。");
        if (settings.MountCacheMaxSizeBytes is < 0 or > 1L << 50) errors.Add("挂载缓存上限必须介于 0 和 1 PB 之间（0 表示不限）。");
        // The LAN transfer listener is fixed-port on purpose, because a firewall rule, a QR code and an address
        // somebody types all name this number. The range is the one the listener itself would accept; it is
        // checked against that listener's own bounds by a test in FengSync.Tests, since Core cannot see them.
        if (settings.LanTransferPort is < 1024 or > 65535) errors.Add("局域网快传端口必须介于 1024 和 65535 之间。");
        if (!TryValidateProxy(settings.RcloneProxy, out var proxyError)) errors.Add(proxyError);
        if (double.IsNaN(settings.MainWindowSidebarWidth) || double.IsInfinity(settings.MainWindowSidebarWidth) || settings.MainWindowSidebarWidth is < 220 or > 320) errors.Add("主窗口侧栏宽度必须介于 220 和 320 之间。");
        if (settings.MainWindowWidth is { } windowWidth && (double.IsNaN(windowWidth) || double.IsInfinity(windowWidth) || windowWidth is < 800 or > 10000)) errors.Add("主窗口宽度必须介于 800 和 10000 之间。");
        if (settings.MainWindowHeight is { } windowHeight && (double.IsNaN(windowHeight) || double.IsInfinity(windowHeight) || windowHeight is < 500 or > 10000)) errors.Add("主窗口高度必须介于 500 和 10000 之间。");
        if (!string.IsNullOrWhiteSpace(settings.SkippedUpdateVersion) && !Updates.ReleaseVersion.TryParse(settings.SkippedUpdateVersion, out _)) errors.Add("忽略的更新版本无效。");
        return errors;
    }

    /// <summary>
    /// Accepts an empty value, or a host:port / scheme://host:port address. The scheme is deliberately not
    /// policed: rclone's HTTP client hands anything that is not <c>socks5</c>/<c>socks5h</c> to its HTTP
    /// proxy path, so rejecting an unusual scheme here would refuse an address the child would happily use.
    /// What is rejected is input that cannot become an address at all — an embedded space, or no host.
    /// </summary>
    private static bool TryValidateProxy(string? value, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(value)) return true;
        var text = value.Trim();
        if (text.Any(char.IsWhiteSpace))
        {
            error = "代理服务器地址不能包含空格。";
            return false;
        }
        var candidate = text.Contains("://", StringComparison.Ordinal) ? text : "http://" + text;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
        {
            error = "代理服务器地址无效，请填写 host:port（如 proxy.corp:8080）或带协议的完整地址。";
            return false;
        }
        return true;
    }
}
