using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WarpWhitelist.Core;

/// <summary>
/// Cloudflare WARP 的 settings.json 读写封装。
/// 只处理 split tunnel 相关键：include 模式对应 included_ips / included_hosts，
/// exclude 模式对应 excluded_ips / excluded_hosts；其余字段（version、always_on、operation_mode 等）原样保留。
/// 关键事实：warp-svc 通过“文件里存在哪一套键”推断 split_tunnel_mode，
/// 所以切换模式 = 改键名（excluded_* ↔ included_*）。
/// </summary>
public sealed class SplitTunnelSettings
{
    /// <summary>WARP 服务在 SCM 里的服务名。</summary>
    public const string ServiceName = "CloudflareWARP";

    /// <summary>WARP 配置目录（warp-svc 创建，管理员可写）。</summary>
    public static string ConfigDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Cloudflare");

    /// <summary>WARP 的本地设置文件路径。</summary>
    public static string SettingsPath { get; } = Path.Combine(ConfigDir, "settings.json");

    /// <summary>每次“应用”前的自动备份目录。</summary>
    public static string BackupDir { get; } = Path.Combine(ConfigDir, "WarpWhitelistBackups");

    /// <summary>当前是否为 include（白名单）模式。</summary>
    public bool IsIncludeMode { get; private set; }

    /// <summary>include 模式下的域名条目。</summary>
    public IReadOnlyList<string> IncludedHosts { get; private set; } = Array.Empty<string>();

    /// <summary>include 模式下的 IP / IP 段条目。</summary>
    public IReadOnlyList<string> IncludedIps { get; private set; } = Array.Empty<string>();

    /// <summary>exclude 模式下的域名条目。</summary>
    public IReadOnlyList<string> ExcludedHosts { get; private set; } = Array.Empty<string>();

    /// <summary>exclude 模式下的 IP / IP 段条目。</summary>
    public IReadOnlyList<string> ExcludedIps { get; private set; } = Array.Empty<string>();

    /// <summary>当前 exclude 模式下黑名单条目总数（include 模式下为 0），仅用于界面提示。</summary>
    public int ExcludedCount => ExcludedHosts.Count + ExcludedIps.Count;

    /// <summary>当前生效模式下的域名条目（备份校验用）。</summary>
    public IReadOnlyList<string> ActiveHosts => IsIncludeMode ? IncludedHosts : ExcludedHosts;

    /// <summary>当前生效模式下的 IP / 网段条目（备份校验用）。</summary>
    public IReadOnlyList<string> ActiveIps => IsIncludeMode ? IncludedIps : ExcludedIps;

    /// <summary>构造一个空快照（设置文件读取失败时用于占位，不写盘）。</summary>
    public static SplitTunnelSettings CreateEmpty() => new();

    /// <summary>读取当前 settings.json，得到模式与白名单内容。</summary>
    public static SplitTunnelSettings Load() => Load(SettingsPath);

    /// <summary>读取任意一个 settings.json 形式（或备份）的文件。</summary>
    public static SplitTunnelSettings Load(string path)
    {
        var root = ReadRoot(path);
        return new SplitTunnelSettings
        {
            // include 模式下文件里是 included_ips / included_hosts；否则视为 exclude
            IsIncludeMode = root.ContainsKey("included_ips") || root.ContainsKey("included_hosts"),
            IncludedHosts = ReadEntries(root["included_hosts"]),
            IncludedIps = ReadEntries(root["included_ips"]),
            ExcludedHosts = ReadEntries(root["excluded_hosts"]),
            ExcludedIps = ReadEntries(root["excluded_ips"]),
        };
    }

    /// <summary>
    /// 把白名单写入 settings.json 并切换为 include 模式：删除 exclude 键，写入 include 键。
    /// 调用前必须已经停止 CloudflareWARP 服务，否则 warp-svc 会用内存状态覆盖文件。
    /// </summary>
    public static void WriteWhitelist(IReadOnlyList<string> hosts, IReadOnlyList<string> ips)
    {
        var root = ReadRoot(SettingsPath);
        root.Remove("excluded_ips");
        root.Remove("excluded_hosts");
        root["included_ips"] = ToPairArray(ips);
        root["included_hosts"] = ToPairArray(hosts);

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            // 不转义非 ASCII 字符，写出来的文件保持可读
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        var json = root.ToJsonString(options);

        // 原子写：先写同目录临时文件，再一次性替换，避免留下半截文件
        var temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, SettingsPath, overwrite: true);
    }

    /// <summary>把当前 settings.json 复制一份到备份目录，返回备份文件路径。</summary>
    public static string CreateBackup()
    {
        Directory.CreateDirectory(BackupDir);
        var dest = Path.Combine(BackupDir, $"settings-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        File.Copy(SettingsPath, dest, overwrite: false);
        return dest;
    }

    /// <summary>用备份覆盖 settings.json（调用前必须已停止服务）。</summary>
    public static void RestoreBackup(string backupPath)
    {
        File.Copy(backupPath, SettingsPath, overwrite: true);
    }

    /// <summary>读取并解析 settings.json 顶层对象；共享读，避免和 warp-svc 抢文件锁。</summary>
    private static JsonObject ReadRoot(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var node = JsonNode.Parse(fs, nodeOptions: null, documentOptions: new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
        return node as JsonObject ?? throw new InvalidDataException("settings.json 顶层不是 JSON 对象");
    }

    /// <summary>读取形如 [["example.com", null], ...] 的条目数组（也兼容纯字符串形式）。</summary>
    private static List<string> ReadEntries(JsonNode? node)
    {
        var list = new List<string>();
        if (node is not JsonArray array) return list;
        foreach (var item in array)
        {
            if (item is JsonArray pair && pair.Count > 0 && pair[0] is JsonValue a && a.TryGetValue<string>(out var s))
            {
                list.Add(s);
            }
            else if (item is JsonValue b && b.TryGetValue<string>(out var s2))
            {
                list.Add(s2);
            }
        }
        return list;
    }

    /// <summary>把字符串集合写成 WARP 认识的 [value, null] 两元组数组。</summary>
    private static JsonArray ToPairArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            // 第二项保持 null，与原文件格式一致
            array.Add(new JsonArray(JsonValue.Create(value), null));
        }
        return array;
    }
}
