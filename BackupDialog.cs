using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using WarpWhitelist.Core;

namespace WarpWhitelist;

/// <summary>
/// 备份文件选择框：列出 WarpWhitelistBackups 目录下的备份（按文件名倒序，最新的在最上面），
/// 每一项后面附上该备份内容的摘要。选中后通过 SelectedBackup 返回完整路径。
/// </summary>
public sealed class BackupDialog : Form
{
    private readonly ListBox _list = new();
    private readonly List<string> _paths = new();
    private readonly Button _restoreBtn;

    /// <summary>用户选中的备份文件路径（取消时为 null）。</summary>
    public string? SelectedBackup { get; private set; }

    public BackupDialog()
    {
        Text = "恢复备份";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(600, 440);
        BackColor = UiStyle.Surface;
        Font = UiStyle.BaseFont();
        AutoScaleMode = AutoScaleMode.Dpi;

        var hint = new Label
        {
            Text = "备份目录：" + SplitTunnelSettings.BackupDir,
            AutoSize = false,
            AutoEllipsis = true,
            Bounds = new Rectangle(16, 14, 568, 20),
            ForeColor = UiStyle.Muted,
        };

        _list.SetBounds(16, 42, 568, 326);
        _list.IntegralHeight = false;
        _list.BorderStyle = BorderStyle.FixedSingle;
        _list.BackColor = UiStyle.Bg;
        _list.ForeColor = UiStyle.Text;
        _list.HorizontalScrollbar = true;
        // 自绘列表项：默认黑底白字，选中项金底黑字（系统默认的蓝底选中色跟黑金主题不搭）
        _list.DrawMode = DrawMode.OwnerDrawFixed;
        _list.ItemHeight = _list.LogicalToDeviceUnits(22);
        _list.DrawItem += BackupList_DrawItem;
        _list.DoubleClick += (_, _) => AcceptSelection();

        var openDir = UiStyle.CreateButton("打开文件夹", primary: false);
        openDir.SetBounds(16, 384, 104, 30);
        openDir.Click += (_, _) => OpenBackupDir();

        var cancel = UiStyle.CreateButton("取消", primary: false);
        cancel.SetBounds(16 + 568 - 88, 384, 88, 30);
        cancel.DialogResult = DialogResult.Cancel;

        _restoreBtn = UiStyle.CreateButton("恢复选中", primary: true);
        _restoreBtn.SetBounds(cancel.Left - 8 - 104, 384, 104, 30);
        UiStyle.SetPrimaryEnabled(_restoreBtn, false);
        _restoreBtn.Click += (_, _) => AcceptSelection();
        // 选中项变化时启用 / 禁用“恢复选中”（放在 _restoreBtn 赋值之后订阅，避免空引用警告）
        _list.SelectedIndexChanged += (_, _) => UiStyle.SetPrimaryEnabled(_restoreBtn, _list.SelectedIndex >= 0);

        Controls.AddRange(new Control[] { hint, _list, openDir, cancel, _restoreBtn });
        AcceptButton = _restoreBtn;
        CancelButton = cancel;

        Load += (_, _) => LoadBackups();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.DisableRoundedCorners(Handle);
        Native.UseDarkTitleBar(Handle);
    }

    /// <summary>列表项自绘：默认黑底白字，选中项金底黑字（和主窗口的选中行一致）。</summary>
    private void BackupList_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var selected = (e.State & DrawItemState.Selected) != 0;
        using (var bg = new SolidBrush(selected ? UiStyle.Accent : UiStyle.Bg))
        {
            e.Graphics.FillRectangle(bg, e.Bounds);
        }
        var text = _list.Items[e.Index]?.ToString() ?? string.Empty;
        var textBounds = new Rectangle(e.Bounds.Left + 8, e.Bounds.Top, e.Bounds.Width - 8, e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, text, Font, textBounds, selected ? UiStyle.OnAccent : UiStyle.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }

    /// <summary>扫描备份目录并填充列表。</summary>
    private void LoadBackups()
    {
        _list.Items.Clear();
        _paths.Clear();

        if (!Directory.Exists(SplitTunnelSettings.BackupDir))
        {
            _list.Items.Add("（还没有备份：每次点“应用并生效”或“恢复备份”时会自动生成）");
            return;
        }

        var files = new DirectoryInfo(SplitTunnelSettings.BackupDir)
            .GetFiles("settings-*.json")
            .OrderByDescending(f => f.Name)
            .ToList();

        if (files.Count == 0)
        {
            _list.Items.Add("（备份目录为空）");
            return;
        }

        foreach (var f in files)
        {
            string desc;
            try
            {
                var s = SplitTunnelSettings.Load(f.FullName);
                desc = s.IsIncludeMode
                    ? $"白名单模式：{s.IncludedHosts.Count} 个域名，{s.IncludedIps.Count} 个 IP/网段"
                    : $"黑名单模式：{s.ExcludedCount} 条";
            }
            catch
            {
                desc = "无法解析的文件";
            }
            _paths.Add(f.FullName);
            _list.Items.Add($"{f.Name}    （{desc}）");
        }
    }

    /// <summary>确认选中并把路径交给调用方。</summary>
    private void AcceptSelection()
    {
        if (_list.SelectedIndex < 0 || _list.SelectedIndex >= _paths.Count) return;
        SelectedBackup = _paths[_list.SelectedIndex];
        DialogResult = DialogResult.OK;
        Close();
    }

    private void OpenBackupDir()
    {
        try
        {
            Directory.CreateDirectory(SplitTunnelSettings.BackupDir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + SplitTunnelSettings.BackupDir + "\"") { UseShellExecute = true });
        }
        catch
        {
            // 打不开资源管理器不影响其它功能
        }
    }
}
