namespace WarpWhitelist.Core;

/// <summary>添加候选条目时，单个候选的去向。</summary>
public enum CandidateOutcome
{
    /// <summary>是新的，会加进列表。</summary>
    Add,
    /// <summary>列表里已经有完全相同的条目。</summary>
    Duplicate,
    /// <summary>已经被列表里现有的通配条目覆盖（再加就是冗余）。</summary>
    Covered,
}

/// <summary>单个候选条目的判定：Covered 时 CoveredBy 是覆盖它的那个现有条目。</summary>
public sealed record CandidateDecision(WhitelistEntry Entry, CandidateOutcome Outcome, string? CoveredBy);

/// <summary>
/// 一次“添加若干候选条目”的纯计算结果：
/// ToAdd 是真正要加进去的新条目；Skipped 是没加进去的（重复 / 已被现有通配覆盖）；
/// Superseded 是加进来之后会被新通配条目覆盖、变得冗余的现有条目（如已有 www.pixiv.net，新加 *.pixiv.net）。
/// </summary>
public sealed record AddPlan(IReadOnlyList<WhitelistEntry> ToAdd, IReadOnlyList<CandidateDecision> Skipped, IReadOnlyList<WhitelistEntry> Superseded);

/// <summary>
/// 白名单编辑的纯逻辑：候选条目的去重 / 覆盖判定 / 根域推导，不碰界面也不碰磁盘。
/// 输入框添加、批量粘贴、右键补齐、嗅探器结果统一走这里。
/// </summary>
public static class WhitelistPlanner
{
    /// <summary>计算把 candidates 并入 existing 的结果（纯函数，不修改入参）。</summary>
    public static AddPlan Plan(IReadOnlyList<WhitelistEntry> existing, IEnumerable<WhitelistEntry> candidates)
    {
        var existingValues = new HashSet<string>(existing.Select(e => e.Value), StringComparer.OrdinalIgnoreCase);
        var toAdd = new List<WhitelistEntry>();
        var skipped = new List<CandidateDecision>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // 同一批候选内部的重复只算一次

        foreach (var candidate in candidates)
        {
            if (!seen.Add(candidate.Value)) continue;

            if (existingValues.Contains(candidate.Value))
            {
                skipped.Add(new CandidateDecision(candidate, CandidateOutcome.Duplicate, null));
                continue;
            }

            // 域名类候选：看看是不是已经被现有通配条目罩住了
            if (EntryCoverage.IsHostLike(candidate.Kind))
            {
                var cover = existing.FirstOrDefault(e => EntryCoverage.IsHostLike(e.Kind) && EntryCoverage.Covers(e.Value, candidate.Value));
                if (cover is not null)
                {
                    skipped.Add(new CandidateDecision(candidate, CandidateOutcome.Covered, cover.Value));
                    continue;
                }
            }

            toAdd.Add(candidate);
        }

        // 这一批新加的通配条目会让哪些现有条目变冗余
        var superseded = new List<WhitelistEntry>();
        foreach (var entry in existing)
        {
            if (!EntryCoverage.IsHostLike(entry.Kind)) continue;
            if (toAdd.Any(a => a.Kind == EntryKind.Wildcard && EntryCoverage.Covers(a.Value, entry.Value)))
            {
                superseded.Add(entry);
            }
        }

        return new AddPlan(toAdd, skipped, superseded);
    }

    /// <summary>
    /// 为一条域名 / 通配条目生成“根域 + 通配”候选：根域由 Public Suffix List 求 eTLD+1，
    /// 结果固定是 [根域（普通域名）, *.根域（通配域名）]，由调用方自己决定展示与去重。
    /// IP、网段、以及本身是公共后缀的输入推不出根域，返回空列表。
    /// </summary>
    public static IReadOnlyList<WhitelistEntry> BuildRootPair(WhitelistEntry entry)
    {
        if (!EntryCoverage.IsHostLike(entry.Kind)) return Array.Empty<WhitelistEntry>();
        var host = entry.Kind == EntryKind.Wildcard ? entry.Value[2..] : entry.Value;
        var root = PublicSuffix.GetRegistrableDomain(host);
        if (root is null) return Array.Empty<WhitelistEntry>();
        return new[]
        {
            new WhitelistEntry(root, EntryKind.Host),
            new WhitelistEntry("*." + root, EntryKind.Wildcard),
        };
    }

    /// <summary>
    /// 嗅探器用：为一个在 DNS 缓存里发现的域名生成建议条目——
    /// 能求到根域就给“根域 + *.根域”，求不到（本身是公共后缀之类）就只给域名本身。
    /// </summary>
    public static IReadOnlyList<WhitelistEntry> SuggestEntriesForHost(string host)
    {
        var hostEntry = new WhitelistEntry(host, EntryKind.Host);
        var pair = BuildRootPair(hostEntry);
        return pair.Count > 0 ? pair : new[] { hostEntry };
    }
}
