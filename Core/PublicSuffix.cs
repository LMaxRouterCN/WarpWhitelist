using System.Globalization;
using System.Reflection;

namespace WarpWhitelist.Core;

/// <summary>
/// 内嵌的 Public Suffix List（publicsuffix.org，MPL-2.0，数据在 Resources/public_suffix_list.dat）解析器，
/// 作用是把域名归约到“可注册根域”（eTLD+1）：
///   www.pixiv.net → pixiv.net；a.b.co.uk → b.co.uk；foo.github.io → foo.github.io。
/// ICANN 段和 PRIVATE 段都参与匹配——github.io / pages.dev 这类私有后缀如果被当成普通域名，
/// 算出来的“根域”就会是 github.io，按通配加白名单等于把整个 GitHub Pages 都代理了，显然不对。
/// </summary>
public static class PublicSuffix
{
    /// <summary>内嵌资源的逻辑名（csproj 里 EmbeddedResource 的 LogicalName）。</summary>
    private const string ResourceName = "WarpWhitelist.Resources.public_suffix_list.dat";

    /// <summary>规则表是只读的，首次用到时才解析（lazy，线程安全）。</summary>
    private static readonly Lazy<RuleSet> Rules = new(LoadRules, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>国际化域名 ↔ punycode 转换器。</summary>
    private static readonly IdnMapping Idn = new();

    /// <summary>解析后的规则集合：三张哈希表都以 punycode 小写形式存放。</summary>
    private sealed record RuleSet(HashSet<string> Normal, HashSet<string> Wildcard, HashSet<string> Exception);

    /// <summary>
    /// 求域名的可注册根域（eTLD+1）。host 应为小写 ASCII（punycode）域名；
    /// 传进来的本身就是公共后缀（com、co.uk、github.io）或单标签主机名时返回 null。
    /// </summary>
    public static string? GetRegistrableDomain(string? host)
    {
        if (string.IsNullOrEmpty(host)) return null;
        var h = host.TrimEnd('.');
        if (h.Length == 0) return null;
        var labels = h.Split('.');
        if (labels.Length < 2) return null;
        foreach (var label in labels)
        {
            if (label.Length == 0) return null;
        }

        var set = Rules.Value;

        // 1) 例外规则优先：!www.ck 表示 www.ck 的公共后缀其实是 ck（去掉最左标签）
        for (var i = 0; i < labels.Length; i++)
        {
            var candidate = string.Join('.', labels, i, labels.Length - i);
            if (set.Exception.Contains(candidate))
            {
                var suffixLabels = labels.Length - i - 1; // 例外规则去掉最左标签后的标签数 = 公共后缀标签数
                var take = suffixLabels + 1;              // 可注册域名 = 公共后缀 + 前一级标签
                return take > labels.Length ? null : string.Join('.', labels, labels.Length - take, take);
            }
        }

        // 2) 普通规则 / 通配规则：取匹配标签数最多的那条
        var best = 0; // 公共后缀的标签数
        for (var i = 0; i < labels.Length; i++)
        {
            var count = labels.Length - i;
            var candidate = string.Join('.', labels, i, count);
            if (set.Normal.Contains(candidate) && count > best) best = count;

            // 通配规则 *.base：要求 host 至少比 base 多一个标签，匹配上的公共后缀 = base 再多一级（即 count）
            if (count >= 2)
            {
                var baseName = string.Join('.', labels, i + 1, count - 1);
                if (set.Wildcard.Contains(baseName) && count > best) best = count;
            }
        }

        // 3) 没有任何规则命中：PSL 默认规则 "*"，最后一级标签就是公共后缀
        if (best == 0) best = 1;

        var regTake = best + 1;
        return regTake > labels.Length ? null : string.Join('.', labels, labels.Length - regTake, regTake);
    }

    /// <summary>读取内嵌的 PSL 文本并拆成三张规则表。</summary>
    private static RuleSet LoadRules()
    {
        var normal = new HashSet<string>(StringComparer.Ordinal);
        var wildcard = new HashSet<string>(StringComparer.Ordinal);
        var exception = new HashSet<string>(StringComparer.Ordinal);

        using var stream = typeof(PublicSuffix).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("程序缺少内嵌资源：" + ResourceName);
        using var reader = new StreamReader(stream);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var text = line.Trim();
            if (text.Length == 0 || text.StartsWith("//", StringComparison.Ordinal)) continue; // 注释 / 空行

            if (text.StartsWith('!'))
            {
                var d = ToAscii(text[1..]);
                if (d != null) exception.Add(d);
            }
            else if (text.StartsWith("*.", StringComparison.Ordinal))
            {
                var d = ToAscii(text[2..]);
                if (d != null) wildcard.Add(d);
            }
            else if (text == "*")
            {
                // PSL 的默认规则，算法里已经兜底处理，不需要入表
            }
            else
            {
                var d = ToAscii(text);
                if (d != null) normal.Add(d);
            }
        }
        return new RuleSet(normal, wildcard, exception);
    }

    /// <summary>把 PSL 规则里的域名统一转成小写 ASCII（punycode）；非法规则返回 null（直接忽略该行）。</summary>
    private static string? ToAscii(string domain)
    {
        try
        {
            return Idn.GetAscii(domain).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
