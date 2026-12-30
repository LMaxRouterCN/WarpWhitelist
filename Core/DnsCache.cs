using System.Management;
using System.Runtime.InteropServices;

namespace WarpWhitelist.Core;

/// <summary>
/// 系统 DNS 解析缓存的读取与清空（“域名嗅探”功能的数据源）。
/// 枚举走 WMI 的 MSFT_DNSClientCache 类（root\StandardCimv2）：
/// dnsapi.dll 里未公开的 DnsGetCacheDataTable / DnsGetCacheDataTableEx 在 Windows 11 25H2 上实测恒返回失败
/// （包装函数先检查一个内部全局门控，为 0 就直接返回），所以不用它；
/// 清空仍用 dnsapi 导出的 DnsFlushResolverCache（实测可用）。
/// </summary>
public static class DnsCache
{
    /// <summary>MSFT_DNSClientCache 所在的 WMI 命名空间。</summary>
    private const string WmiScope = @"\\.\root\StandardCimv2";

    /// <summary>只取 Entry（记录名）一列；RecordType 等列在 WQL 里不是合法属性名。</summary>
    private const string WmiQuery = "SELECT Entry FROM MSFT_DNSClientCache";

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern int DnsFlushResolverCache();

    /// <summary>清空系统 DNS 解析缓存；失败返回 false（不抛异常）。</summary>
    public static bool Flush()
    {
        try
        {
            return DnsFlushResolverCache() != 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 读取系统 DNS 缓存里当前所有像公网域名的记录名（小写、去重；过滤反查 / 本地名 / 带下划线的噪音）。
    /// 任何失败都返回空集合，不抛异常。阻塞调用（WMI 查询），请放在后台线程。
    /// </summary>
    public static HashSet<string> EnumerateDomains()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var scope = new ManagementScope(WmiScope);
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(WmiQuery));
            foreach (ManagementObject row in searcher.Get())
            {
                using (row)
                {
                    if (row["Entry"] is not string raw) continue;
                    var domain = NormalizeCacheName(raw);
                    if (domain != null) result.Add(domain);
                }
            }
        }
        catch
        {
            // WMI 不可用 / 类不存在：当作缓存为空，界面会显示没有发现候选
        }
        return result;
    }

    /// <summary>把缓存里的记录名过滤 / 规范成可加白名单的域名；不是公网域名形态的返回 null。</summary>
    public static string? NormalizeCacheName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var name = raw.Trim().TrimEnd('.');
        if (name.Length == 0) return null;
        // 反查记录（in-addr.arpa / ip6.arpa）和 mDNS 的 .local 不是要代理的目标
        if (name.EndsWith(".arpa", StringComparison.OrdinalIgnoreCase)) return null;
        if (name.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) return null;
        // 下划线是 SRV/TXT 之类记录名的常见写法，不可能是可访问的网站主机名
        if (name.Contains('_')) return null;
        if (!EntryValidator.TryNormalizeHostname(name, out var host)) return null;
        // 最后一级不像域名（纯数字 / 太短）就丢掉
        var lastDot = host.LastIndexOf('.');
        var tld = host[(lastDot + 1)..];
        if (tld.Length < 2 || !tld.Any(char.IsAsciiLetter)) return null;
        return host;
    }
}
