namespace WarpWhitelist.Core;

/// <summary>一次成功应用的结果：SecurityBackupPath 是“应用前”那份配置的备份路径。</summary>
public sealed record ApplyResult(string BackupPath);

/// <summary>
/// “应用并生效”与“恢复备份”的完整流程编排（必须在后台线程执行）。
/// 主流程：备份 → 停服务 → 写 settings.json → 起服务 → 用 warp-cli 回读校验；
/// 任一步失败都回滚到操作前的配置，保证不会把 WARP 留在半截状态。
/// </summary>
public static class WhitelistApplier
{
    /// <summary>把白名单写入配置并切换为 include 模式，返回应用前配置的备份路径。</summary>
    public static ApplyResult ApplyWhitelist(IReadOnlyList<string> hosts, IReadOnlyList<string> ips, IProgress<string> progress)
    {
        progress.Report("正在备份 settings.json…");
        var backup = SplitTunnelSettings.CreateBackup();

        progress.Report("正在停止 CloudflareWARP 服务…");
        WarpServiceController.Stop(TimeSpan.FromSeconds(30));

        try
        {
            SplitTunnelSettings.WriteWhitelist(hosts, ips);
        }
        catch
        {
            // 写入失败：服务还停着，尽力拉起来再抛原始异常
            TryStartService();
            throw;
        }

        try
        {
            progress.Report("正在启动 CloudflareWARP 服务…");
            WarpServiceController.Start(TimeSpan.FromSeconds(60));

            progress.Report("正在校验应用结果…");
            var error = WarpCli.WaitForApplied("include", hosts, ips, TimeSpan.FromSeconds(20));
            if (error != null)
                throw new InvalidOperationException("warp-cli 读回的结果与写入内容不符：" + error);
        }
        catch
        {
            progress.Report("校验未通过，正在回滚到应用前的配置…");
            Rollback(backup);
            throw;
        }

        return new ApplyResult(backup);
    }

    /// <summary>用指定备份覆盖当前 settings.json（含模式），返回恢复前配置的备份路径。</summary>
    public static ApplyResult RestoreBackup(string backupPath, IProgress<string> progress)
    {
        // 先解析备份文件，拿到恢复后应该出现的状态（用于校验）
        var target = SplitTunnelSettings.Load(backupPath);

        progress.Report("正在备份当前 settings.json…");
        var safety = SplitTunnelSettings.CreateBackup();

        progress.Report("正在停止 CloudflareWARP 服务…");
        WarpServiceController.Stop(TimeSpan.FromSeconds(30));

        try
        {
            SplitTunnelSettings.RestoreBackup(backupPath);
        }
        catch
        {
            TryStartService();
            throw;
        }

        try
        {
            progress.Report("正在启动 CloudflareWARP 服务…");
            WarpServiceController.Start(TimeSpan.FromSeconds(60));

            progress.Report("正在校验恢复结果…");
            var expectedMode = target.IsIncludeMode ? "include" : "exclude";
            var error = WarpCli.WaitForApplied(expectedMode, target.ActiveHosts, target.ActiveIps, TimeSpan.FromSeconds(20));
            if (error != null)
                throw new InvalidOperationException("warp-cli 读回的结果与备份内容不符：" + error);
        }
        catch
        {
            progress.Report("校验未通过，正在回滚到恢复前的配置…");
            Rollback(safety);
            throw;
        }

        return new ApplyResult(safety);
    }

    /// <summary>尽力启动服务（用于失败路径的收尾，异常不向外抛）。</summary>
    private static void TryStartService()
    {
        try { WarpServiceController.Start(TimeSpan.FromSeconds(60)); } catch { /* 保留调用方的原始异常 */ }
    }

    /// <summary>回滚：停服务 → 恢复备份 → 起服务。每一步都吞咽异常，不能盖掉调用方的原始异常。</summary>
    private static void Rollback(string backupPath)
    {
        try { WarpServiceController.Stop(TimeSpan.FromSeconds(30)); } catch { /* 忽略 */ }
        try { SplitTunnelSettings.RestoreBackup(backupPath); } catch { /* 忽略 */ }
        try { WarpServiceController.Start(TimeSpan.FromSeconds(60)); } catch { /* 忽略 */ }
    }
}
