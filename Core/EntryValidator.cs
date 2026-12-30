using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace WarpWhitelist.Core;

/// <summary>条目类型：域名 / 通配域名（*.example.com）/ 单个 IP / CIDR 网段。</summary>
public enum EntryKind
{
    Host,
    Wildcard,
    Ip,
    IpRange,
}

/// <summary>校验结果：是否合法、类型、规范化后的值、错误信息。</summary>
public readonly record struct EntryValidation(bool IsValid, EntryKind Kind, string Normalized, string? Error)
{
    /// <summary>构造一个失败结果。</summary>
    public static EntryValidation Fail(string error) => new(false, EntryKind.Host, string.Empty, error);
}

/// <summary>白名单条目的校验与规范化：域名、通配域名、IPv4/IPv6 地址、CIDR 网段。</summary>
public static class EntryValidator
{
    /// <summary>域名最大长度（DNS 规范）。</summary>
    public const int MaxHostLength = 253;

    /// <summary>国际化域名 ↔ punycode 转换器。</summary>
    private static readonly IdnMapping Idn = new();

    /// <summary>校验一条原始输入。合法时 Normalized 为可直接写入 settings.json 的形式。</summary>
    public static EntryValidation Validate(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0) return EntryValidation.Fail("请输入域名、IP 或 IP 网段");
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch)) return EntryValidation.Fail("条目不能包含空白字符");
        }

        // 粘贴进来的链接（或省略协议头的 "域名/路径"）先取出其中的主机名，再走同一套校验
        if (LooksLikeUrl(text))
        {
            if (!TryGetUrlHost(text, out var host)) return EntryValidation.Fail("链接格式不正确，无法识别其中的域名");
            var fromUrl = ValidateTarget(host);
            return fromUrl.IsValid ? fromUrl : EntryValidation.Fail($"链接中的主机名不合法：{host}");
        }

        if (text.Length > MaxHostLength) return EntryValidation.Fail("条目太长（最多 253 个字符）");
        if (text.Contains('/')) return ValidateCidr(text);
        return ValidateTarget(text);
    }

    /// <summary>校验一个已经是“目标本体”的字符串：IP、普通域名或通配域名（不含 CIDR、不含链接）。</summary>
    private static EntryValidation ValidateTarget(string text)
    {
        if (text.Length > MaxHostLength) return EntryValidation.Fail("条目太长（最多 253 个字符）");
        if (TryParseIp(text, out _)) return new EntryValidation(true, EntryKind.Ip, text, null);
        if (text.Contains(':')) return EntryValidation.Fail("IPv6 地址格式不正确");
        if (text.StartsWith("*.", StringComparison.Ordinal)) return ValidateWildcard(text);
        if (text.Contains('*')) return EntryValidation.Fail("通配符只能写成 *.example.com 的形式");
        if (TryNormalizeHostname(text, out var host)) return new EntryValidation(true, EntryKind.Host, host, null);
        return EntryValidation.Fail("不是合法的域名、IP 或 IP 网段");
    }

    /// <summary>
    /// 校验通配域名 "*.example.com"：后缀必须是合法域名，而且不能只是公共后缀本身——
    /// *.com、*.co.uk、*.github.io 这种一巴掌拍掉整个 TLD 或整个托管平台的写法直接拒绝。
    /// </summary>
    private static EntryValidation ValidateWildcard(string text)
    {
        var suffixRaw = text[2..];
        if (suffixRaw.Length == 0) return EntryValidation.Fail("通配域名缺少域名部分，应写成 *.example.com 的形式");
        if (suffixRaw.Contains('*')) return EntryValidation.Fail("通配符只能出现在最前面");
        if (suffixRaw.Contains(':') || TryParseIp(suffixRaw, out _)) return EntryValidation.Fail("通配符只能用于域名，不能用于 IP");
        // 单标签后缀（*.com 之类）连普通域名都算不上，单独给出更直观的提示
        if (!suffixRaw.Contains('.')) return EntryValidation.Fail("通配域名的主体至少要有两级，例如 *.example.com");
        if (!TryNormalizeHostname(suffixRaw, out var suffix)) return EntryValidation.Fail("通配域名的主体不是合法域名");
        if (PublicSuffix.GetRegistrableDomain(suffix) is null)
        {
            return EntryValidation.Fail($"通配范围过大：“{suffix}”是公共后缀，请在前面加上站点名（例如 *.example.{suffix}）");
        }
        return new EntryValidation(true, EntryKind.Wildcard, "*." + suffix, null);
    }

    /// <summary>
    /// 把域名规范成小写 ASCII（国际化域名转 punycode）并校验格式：
    /// 至少两级，每级 1~63 个字母/数字/连字符，不能以连字符开头或结尾。不合法返回 false。
    /// </summary>
    public static bool TryNormalizeHostname(string? text, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrEmpty(text)) return false;
        var s = text.Trim();
        if (s.Length == 0 || s.Length > MaxHostLength) return false;
        // 只接受“纯主机名”：带协议、路径、通配符、端口、方括号的都不算
        foreach (var ch in s)
        {
            if (char.IsWhiteSpace(ch)) return false;
        }
        if (s.Contains("://", StringComparison.Ordinal) || s.Contains('*') || s.Contains('/') || s.Contains(':') || s.Contains('[') || s.Contains(']')) return false;

        // 非 ASCII（中文等国际化域名）先转 punycode
        if (s.Any(c => c > 0x7F))
        {
            try
            {
                s = Idn.GetAscii(s);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
        s = s.ToLowerInvariant();
        if (!IsValidHostname(s)) return false;
        normalized = s;
        return true;
    }

    /// <summary>
    /// 判断输入是否应按链接来处理（需要先取出主机名）。认三种写法：
    /// 带 "://" 的绝对 URL、"//" 开头的协议相对链接、省略协议头的 "域名[:端口]/路径"。
    /// 省略协议头时必须能解析出带字母的域名主机，避免把 10.0.0.0/8 这类 CIDR 误判成链接。
    /// </summary>
    private static bool LooksLikeUrl(string text)
    {
        if (text.Contains("://", StringComparison.Ordinal)) return true;
        if (text.StartsWith("//", StringComparison.Ordinal)) return true;
        if (!text.Contains('/')) return false;

        // 省略协议头：借用 Uri 把 "域名[:端口]/路径" 拆出主机名；纯 IP / 纯数字开头的不算链接（按 CIDR 走）
        if (!Uri.TryCreate("https://" + text, UriKind.Absolute, out var probe)) return false;
        return probe.HostNameType == UriHostNameType.Dns && probe.Host.Any(char.IsAsciiLetter);
    }

    /// <summary>
    /// 从链接里取出主机名：结果直接参与常规校验（域名小写、国际化域名转 punycode、IPv6 去掉方括号）。
    /// 省略协议头时按 https 补全后再交给 Uri；链接不完整或没有主机名时返回 false。
    /// </summary>
    private static bool TryGetUrlHost(string text, out string host)
    {
        host = string.Empty;
        var candidate = text;
        if (text.StartsWith("//", StringComparison.Ordinal)) candidate = "https:" + text;          // 协议相对链接
        else if (!text.Contains("://", StringComparison.Ordinal)) candidate = "https://" + text;  // 省略了协议头

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)) return false;

        // IdnHost：域名转小写，中文等国际化域名转 punycode，IPv6 去掉方括号——正好是 settings.json 该写的形式
        try
        {
            host = uri.IdnHost;
        }
        catch (ArgumentException)
        {
            return false; // 非法的国际化域名
        }
        return host.Length > 0;
    }

    /// <summary>类型在界面上的中文名。</summary>
    public static string KindDisplayName(EntryKind kind) => kind switch
    {
        EntryKind.Host => "域名",
        EntryKind.Wildcard => "通配域名",
        EntryKind.Ip => "IP",
        EntryKind.IpRange => "IP 段",
        _ => string.Empty,
    };

    /// <summary>校验 CIDR：地址部分必须是合法 IP，前缀在 IPv4 的 0~32 / IPv6 的 0~128 之间。</summary>
    private static EntryValidation ValidateCidr(string text)
    {
        var parts = text.Split('/');
        if (parts.Length != 2) return EntryValidation.Fail("网段格式应为 地址/前缀，例如 203.0.113.0/24");
        if (!TryParseIp(parts[0], out var address)) return EntryValidation.Fail("网段中的 IP 地址格式不正确");
        var maxPrefix = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) || prefix < 0 || prefix > maxPrefix)
        {
            return EntryValidation.Fail($"前缀长度应在 0 到 {maxPrefix} 之间");
        }
        return new EntryValidation(true, EntryKind.IpRange, text, null);
    }

    /// <summary>
    /// 严格解析 IP：IPv4 必须四段十进制（拒绝 "1.2.3" 这类历史简写与前导零），IPv6 交给 IPAddress。
    /// </summary>
    private static bool TryParseIp(string text, out IPAddress address)
    {
        address = IPAddress.None;
        if (text.Contains(':'))
        {
            if (IPAddress.TryParse(text, out var v6) && v6 is not null)
            {
                address = v6;
                return true;
            }
            return false;
        }

        var parts = text.Split('.');
        if (parts.Length != 4) return false;
        foreach (var part in parts)
        {
            if (part.Length is 0 or > 3) return false;
            if (part.Length > 1 && part[0] == '0') return false; // 前导零有歧义，不接收
            if (!byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return false;
        }
        if (IPAddress.TryParse(text, out var v4) && v4 is not null)
        {
            address = v4;
            return true;
        }
        return false;
    }

    /// <summary>校验域名：至少两级，每级 1~63 个字母/数字/连字符，不能以连字符开头或结尾，顶级域不能是纯数字。</summary>
    private static bool IsValidHostname(string text)
    {
        if (!text.Contains('.')) return false; // 单标签主机名不能作为公网白名单目标
        var labels = text.Split('.');
        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63) return false;
            if (label[0] == '-' || label[^1] == '-') return false;
            foreach (var ch in label)
            {
                if (!(char.IsAsciiLetterOrDigit(ch) || ch == '-')) return false;
            }
        }
        // 顶级域不能全是数字：把 "1.2.3"、"01.2.3.4"、"256.1.1.1" 这类写错的 IP 挡在域名之外
        if (!labels[^1].Any(char.IsAsciiLetter)) return false;
        return true;
    }

    /// <summary>按值推断条目类型（用于磁盘 / 导入数据的展示；能通过校验就按校验结果，否则做兜底判断）。</summary>
    public static EntryKind Classify(string value)
    {
        var v = Validate(value);
        if (v.IsValid) return v.Kind;
        if (value.StartsWith("*.", StringComparison.Ordinal)) return EntryKind.Wildcard;
        if (value.Contains('/')) return EntryKind.IpRange;
        if (value.Contains(':')) return EntryKind.Ip;
        var first = value.Length > 0 ? value[0] : 'a';
        return char.IsAsciiDigit(first) ? EntryKind.Ip : EntryKind.Host;
    }
}

/// <summary>界面与导入导出共用的白名单条目。</summary>
public sealed record WhitelistEntry(string Value, EntryKind Kind);
