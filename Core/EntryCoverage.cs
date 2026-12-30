namespace WarpWhitelist.Core;

/// <summary>
/// 条目之间的覆盖关系。WARP 的域名规则是精确匹配，只有通配条目 "*.example.com" 能覆盖
/// 任意层级的子域（www.example.com、a.b.example.com），但**不包含**裸域 example.com 本身
/// （所以全站覆盖要成对写：example.com + *.example.com）。
/// </summary>
public static class EntryCoverage
{
    /// <summary>是否属于“域名类”条目（会写进 included_hosts 的那类：普通域名 / 通配域名）。</summary>
    public static bool IsHostLike(EntryKind kind) => kind is EntryKind.Host or EntryKind.Wildcard;

    /// <summary>
    /// existingValue 这条规则是否覆盖 hostValue：
    /// 完全相等算覆盖；以 "*." 开头的通配条目按标签后缀覆盖其下所有子域（不含裸域）。
    /// </summary>
    public static bool Covers(string existingValue, string hostValue)
    {
        if (string.Equals(existingValue, hostValue, StringComparison.OrdinalIgnoreCase)) return true;
        if (!existingValue.StartsWith("*.", StringComparison.Ordinal)) return false;
        // existingValue = "*.example.com" → 后缀 ".example.com"；hostValue 必须以它结尾且更长
        // （"badexample.com" 结尾不是 ".example.com"，不会误判；裸域 "example.com" 也不满足更长）
        var suffix = existingValue[1..];
        return hostValue.Length > suffix.Length && hostValue.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>条目集合里是否有任意一条（域名类）覆盖给定主机名（含精确相等）。</summary>
    public static bool IsCoveredBy(IEnumerable<WhitelistEntry> entries, string hostValue)
    {
        foreach (var entry in entries)
        {
            if (IsHostLike(entry.Kind) && Covers(entry.Value, hostValue)) return true;
        }
        return false;
    }
}
