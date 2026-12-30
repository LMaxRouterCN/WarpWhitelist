using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WarpWhitelist.Core;

/// <summary>WARP 连接状态（只区分界面需要显示的三种）。</summary>
public enum WarpConnectionState
{
    Unknown,
    Connected,
    Disconnected,
}

/// <summary>warp-cli status 的解析结果：状态 + 附加说明（如断开原因）。</summary>
public sealed record WarpStatusSnapshot(WarpConnectionState State, string Detail);

/// <summary>warp-cli -j settings list 读回的 split tunnel 实际状态。</summary>
public sealed record AppliedSplitTunnel(string Mode, List<string> Hosts, List<string> Ips);

/// <summary>
/// 对 warp-cli.exe 的只读调用封装：读取连接状态、回读 split tunnel 设置做校验。
/// 所有方法都是阻塞的，只允许在后台线程调用。
/// </summary>
public static class WarpCli
{
    /// <summary>warp-cli.exe 的默认安装路径。</summary>
    public static string CliPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Cloudflare", "Cloudflare WARP", "warp-cli.exe");

    /// <summary>warp-cli.exe 是否存在。</summary>
    public static bool Exists => File.Exists(CliPath);

    /// <summary>查询 WARP 连接状态（warp-cli status）。任何失败都返回 Unknown，不抛异常。</summary>
    public static WarpStatusSnapshot QueryStatus()
    {
        if (!Exists) return new WarpStatusSnapshot(WarpConnectionState.Unknown, "找不到 warp-cli.exe");
        try
        {
            var r = Run("status");
            var lines = (r.StdOut + "\n" + r.StdErr)
                .Replace("\r", "")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var state = WarpConnectionState.Unknown;
            string? reason = null;
            foreach (var line in lines)
            {
                if (line.StartsWith("Status update:", StringComparison.OrdinalIgnoreCase))
                {
                    var value = line["Status update:".Length..].Trim();
                    state = value.Equals("Connected", StringComparison.OrdinalIgnoreCase) ? WarpConnectionState.Connected
                        : value.Equals("Disconnected", StringComparison.OrdinalIgnoreCase) ? WarpConnectionState.Disconnected
                        : WarpConnectionState.Unknown;
                }
                else if (line.StartsWith("Reason:", StringComparison.OrdinalIgnoreCase))
                {
                    reason = line["Reason:".Length..].Trim();
                }
            }
            if (state == WarpConnectionState.Unknown)
                return new WarpStatusSnapshot(state, lines.Length > 0 ? lines[0] : "未知输出");
            return new WarpStatusSnapshot(state, reason ?? string.Empty);
        }
        catch (Exception ex)
        {
            return new WarpStatusSnapshot(WarpConnectionState.Unknown, ex.Message);
        }
    }

    /// <summary>读取 warp-cli -j settings list 的 settings 节点；服务未就绪或解析失败返回 null。</summary>
    public static AppliedSplitTunnel? TryQuerySplitTunnel()
    {
        if (!Exists) return null;
        try
        {
            var r = Run("-j settings list");
            if (r.ExitCode != 0) return null;
            using var doc = JsonDocument.Parse(r.StdOut);
            if (!doc.RootElement.TryGetProperty("settings", out var settings)) return null;
            var mode = settings.TryGetProperty("split_tunnel_mode", out var m) ? m.GetString() ?? string.Empty : string.Empty;
            var hosts = ReadValues(settings, "split_tunnel_hosts");
            var ips = ReadValues(settings, "split_tunnel_ips");
            return new AppliedSplitTunnel(mode, hosts, ips);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 在超时时间内反复用 warp-cli 回读设置，确认 split tunnel 已与预期一致。
    /// 返回 null 表示成功；返回字符串表示最后一次看到的失败原因。
    /// （必须在后台线程调用：里面的 Sleep 是等待 warp-svc 的 IPC 就绪所需的最短轮询间隔。）
    /// </summary>
    public static string? WaitForApplied(string expectedMode, IReadOnlyList<string> expectedHosts, IReadOnlyList<string> expectedIps, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        var last = "warp-cli 尚未返回结果";
        while (sw.Elapsed < timeout)
        {
            var snapshot = TryQuerySplitTunnel();
            if (snapshot is null)
            {
                last = "warp-cli 尚未就绪";
            }
            else if (!snapshot.Mode.Equals(expectedMode, StringComparison.OrdinalIgnoreCase))
            {
                last = $"split_tunnel_mode 为 {snapshot.Mode}，期望 {expectedMode}";
            }
            else if (!SameSet(snapshot.Hosts, expectedHosts) || !SameSet(snapshot.Ips, expectedIps))
            {
                last = "白名单条目与写入内容不一致";
            }
            else
            {
                return null; // 成功
            }
            Thread.Sleep(400);
        }
        return last;
    }

    /// <summary>从 split_tunnel_hosts / split_tunnel_ips 的 {value, description} 数组里取出 value。</summary>
    private static List<string> ReadValues(JsonElement settings, string propertyName)
    {
        var list = new List<string>();
        if (!settings.TryGetProperty(propertyName, out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String)
                list.Add(v.GetString()!);
            else if (item.ValueKind == JsonValueKind.String)
                list.Add(item.GetString()!);
        }
        return list;
    }

    /// <summary>忽略大小写与顺序比较两个字符串集合。</summary>
    private static bool SameSet(List<string> a, IReadOnlyList<string> b)
    {
        if (a.Count != b.Count) return false;
        var set = new HashSet<string>(a, StringComparer.OrdinalIgnoreCase);
        foreach (var x in b)
        {
            if (!set.Contains(x)) return false;
        }
        return true;
    }

    private readonly record struct CliResult(int ExitCode, string StdOut, string StdErr);

    /// <summary>运行 warp-cli 并抓取 stdout / stderr，带超时保护。</summary>
    private static CliResult Run(string arguments, int timeoutMs = 10000)
    {
        var psi = new ProcessStartInfo
        {
            FileName = CliPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 warp-cli.exe");
        // 先开始异步读取，避免子进程输出塞满管道缓冲区导致死锁
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(entireProcessTree: true); } catch { /* 忽略清理失败 */ }
            throw new TimeoutException("warp-cli 响应超时");
        }
        p.WaitForExit(); // 确保读取结束
        return new CliResult(p.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }
}
