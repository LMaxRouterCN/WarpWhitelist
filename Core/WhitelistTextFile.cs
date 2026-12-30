using System.Text;

namespace WarpWhitelist.Core;

/// <summary>一次导入的统计结果：成功条目、重复条数、无效行说明。</summary>
public sealed record ImportSummary(int Added, int Duplicates, IReadOnlyList<string> InvalidLines);

/// <summary>导入的中间结果：可直接加入列表的条目 + 统计信息。</summary>
public sealed record ImportOutcome(List<WhitelistEntry> Items, ImportSummary Summary);

/// <summary>白名单的文本文件导入 / 导出（每行一条：# 开头为注释，空行忽略）。</summary>
public static class WhitelistTextFile
{
    /// <summary>文件选择对话框用的过滤器。</summary>
    public const string FileFilter = "白名单文本 (*.txt)|*.txt|所有文件 (*.*)|*.*";

    /// <summary>导出为文本：一行注释头，随后是域名与 IP / 网段。</summary>
    public static void Export(string path, IEnumerable<string> hosts, IEnumerable<string> ips)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# WARP 白名单（每行一条：域名 / 通配域名 *.example.com / IP / CIDR，# 开头为注释）");
        sb.AppendLine("# 导出时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        foreach (var host in hosts) sb.AppendLine(host);
        foreach (var ip in ips) sb.AppendLine(ip);
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// 读取文本文件并校验每一行（只解析，不改界面状态也不写盘）。
    /// existingValues 用来判重：与已有条目或文件里前面出现过的合法行重复的，都会被跳过并计入 Duplicates。
    /// </summary>
    public static ImportOutcome ReadForImport(string path, IEnumerable<string> existingValues)
    {
        var known = new HashSet<string>(existingValues, StringComparer.OrdinalIgnoreCase);
        var items = new List<WhitelistEntry>();
        var invalid = new List<string>();
        var duplicates = 0;
        var lineNo = 0;

        foreach (var rawLine in File.ReadLines(path))
        {
            lineNo++;
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            var v = EntryValidator.Validate(line);
            if (!v.IsValid)
            {
                invalid.Add($"第 {lineNo} 行：{line}（{v.Error}）");
                continue;
            }
            if (!known.Add(v.Normalized))
            {
                duplicates++;
                continue;
            }
            items.Add(new WhitelistEntry(v.Normalized, v.Kind));
        }

        return new ImportOutcome(items, new ImportSummary(items.Count, duplicates, invalid));
    }
}
