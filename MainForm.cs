using System.Drawing;
using System.Text;
using System.Windows.Forms;
using WarpWhitelist.Core;

namespace WarpWhitelist;

/// <summary>
/// 主窗口：管理 WARP 的“白名单（include）”split tunnel 条目。
/// 界面只维护一份内存列表；点“应用并生效”时才真正写盘并重启服务（见 WhitelistApplier）。
/// </summary>
public sealed class MainForm : Form
{
    // ---------- 数据 ----------
    private SplitTunnelSettings _disk = SplitTunnelSettings.CreateEmpty(); // 最近一次从磁盘读到的状态
    private readonly List<WhitelistEntry> _rows = new();                   // 界面上正在编辑的白名单
    private bool _dirty;                                                   // 界面白名单与磁盘白名单是否不一致
    private bool _busy;                                                    // 应用 / 恢复流程进行中，锁定全部交互

    // ---------- 控件 ----------
    private Label _modeValue = null!;
    private Label _statusValue = null!;
    private Panel _banner = null!;
    private Label _bannerLabel = null!;
    private ListView _list = null!;
    private TextBox _input = null!;
    private Button _addBtn = null!;
    private Button _removeBtn = null!;
    private Button _clearBtn = null!;
    private Button _importBtn = null!;
    private Button _exportBtn = null!;
    private Button _applyBtn = null!;
    private Button _refreshBtn = null!;
    private Button _restoreBtn = null!;
    private Label _countLabel = null!;
    private Label _footerStatus = null!;

    public MainForm()
    {
        BuildUi();
    }

    // =====================================================================
    // 生命周期
    // =====================================================================

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Win11 默认给顶层窗口加圆角，这里明确关掉；标题栏切成深色，跟黑金界面配套
        Native.DisableRoundedCorners(Handle);
        Native.UseDarkTitleBar(Handle);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        LoadFromDisk(showErrorDialog: true);
        await RefreshWarpStatusAsync();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_busy)
        {
            // 应用 / 恢复流程进行中不允许关窗（服务可能正处于停止状态）
            e.Cancel = true;
            return;
        }
        if (_dirty && e.CloseReason == CloseReason.UserClosing)
        {
            if (!UiDialog.Confirm(this, "退出", "有未应用的更改，确定退出？"))
            {
                e.Cancel = true;
                return;
            }
        }
        base.OnFormClosing(e);
    }

    // =====================================================================
    // 界面构建
    // =====================================================================

    private void BuildUi()
    {
        Text = "WARP 白名单管理器";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(760, 580);
        MinimumSize = new Size(640, 500);
        BackColor = UiStyle.Bg;
        Font = UiStyle.BaseFont();
        AutoScaleMode = AutoScaleMode.Dpi;

        // ---- 顶部状态区：模式 + WARP 状态 + 右侧 [恢复备份…][刷新] ----
        var header = new Panel { Dock = DockStyle.Top, Height = 70, BackColor = UiStyle.Surface };
        header.Paint += (_, e) =>
        {
            // 底部一条金色细线做黑金点缀
            using var pen = new Pen(UiStyle.Accent);
            e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
        };

        var modeCaption = new Label { Text = "当前模式：", ForeColor = UiStyle.Muted, AutoSize = true, Location = new Point(16, 14) };
        _modeValue = new Label { Text = "读取中…", Font = new Font(Font, FontStyle.Bold), AutoSize = true, Location = new Point(96, 14) };
        var statusCaption = new Label { Text = "WARP 状态：", ForeColor = UiStyle.Muted, AutoSize = true, Location = new Point(16, 41) };
        _statusValue = new Label { Text = "读取中…", AutoSize = true, Location = new Point(96, 41) };

        _refreshBtn = UiStyle.CreateButton("刷新", primary: false);
        _refreshBtn.Size = new Size(84, 28);
        _refreshBtn.Click += RefreshButton_Click;

        _restoreBtn = UiStyle.CreateButton("恢复备份…", primary: false);
        _restoreBtn.Size = new Size(104, 28);
        _restoreBtn.Click += RestoreButton_Click;

        header.Controls.Add(modeCaption);
        header.Controls.Add(_modeValue);
        header.Controls.Add(statusCaption);
        header.Controls.Add(_statusValue);
        header.Controls.Add(_refreshBtn);
        header.Controls.Add(_restoreBtn);
        // 右侧两个按钮跟随窗口宽度（用 Resize 事件定位，避免 Anchor 依赖初始宽度）
        header.Resize += (_, _) => LayoutHeaderButtons(header);

        // ---- 黑名单模式提示条（只在非白名单模式时显示）：黄底黑字 ----
        _banner = new Panel { Dock = DockStyle.Top, Height = 62, BackColor = UiStyle.BannerBg, Visible = false };
        _bannerLabel = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = UiStyle.OnAccent,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Padding = new Padding(16, 0, 16, 0),
        };
        _banner.Controls.Add(_bannerLabel);

        // ---- 主体：标题行 / 列表 / 输入行 / 操作行 ----
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = UiStyle.Bg,
            Padding = new Padding(16, 12, 16, 8),
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));        // 0 标题 + 计数
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // 1 列表
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));    // 2 输入行
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));    // 3 操作行

        // 行 0：说明文字（左）+ 计数（右）
        var titleRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, 6),
        };
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var listTitle = new Label
        {
            Text = "白名单条目（只有这些域名 / IP 段走 WARP 隧道，其余流量直连）",
            AutoSize = true,
            ForeColor = UiStyle.Text,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0),
        };
        _countLabel = new Label
        {
            Text = "共 0 条",
            AutoSize = true,
            ForeColor = UiStyle.Muted,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0),
        };
        titleRow.Controls.Add(listTitle, 0, 0);
        titleRow.Controls.Add(_countLabel, 1, 0);

        // 行 1：列表
        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = true,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = UiStyle.Surface,
            ForeColor = UiStyle.Text,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Margin = new Padding(0, 0, 0, 8),
        };
        _list.Columns.Add("条目", 560);
        _list.Columns.Add("类型", 86);
        _list.Resize += (_, _) => FitListColumns();
        // 黑金主题下系统自带的蓝底选中色不搭，整表自绘（列头 / 整行底色 / 单元格文字）
        _list.OwnerDraw = true;
        _list.DrawColumnHeader += List_DrawColumnHeader;
        _list.DrawItem += List_DrawItem;
        _list.DrawSubItem += List_DrawSubItem;
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete)
            {
                RemoveSelected();
                e.Handled = true;
            }
        };

        // 行 2：输入框 + 添加
        var addRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        addRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        addRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));

        _input = new TextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = UiStyle.SurfaceAlt,
            ForeColor = UiStyle.Text,
            PlaceholderText = "输入域名、IP、CIDR 网段，或粘贴链接（如 https://www.pixiv.net/）",
            Margin = new Padding(0, 4, 8, 2),
        };
        _input.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true; // 不让输入框发出提示音
                AddFromInput();
            }
        };

        _addBtn = UiStyle.CreateButton("添加", primary: false);
        _addBtn.Dock = DockStyle.Fill;
        _addBtn.Margin = new Padding(0, 1, 0, 3);
        _addBtn.Click += (_, _) => AddFromInput();

        addRow.Controls.Add(_input, 0, 0);
        addRow.Controls.Add(_addBtn, 1, 0);

        // 行 3：删除选中 / 清空 …… 导入 / 导出
        var actionRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = new Padding(0, 6, 0, 0) };
        actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
        actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 78));
        actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
        actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));

        _removeBtn = UiStyle.CreateButton("删除选中", primary: false);
        _removeBtn.Dock = DockStyle.Fill;
        _removeBtn.Margin = new Padding(0, 0, 8, 0);
        _removeBtn.Click += (_, _) => RemoveSelected();

        _clearBtn = UiStyle.CreateButton("清空", primary: false);
        _clearBtn.Dock = DockStyle.Fill;
        _clearBtn.Margin = new Padding(0);
        _clearBtn.Click += (_, _) => ClearAll();

        _importBtn = UiStyle.CreateButton("导入…", primary: false);
        _importBtn.Dock = DockStyle.Fill;
        _importBtn.Margin = new Padding(0, 0, 8, 0);
        _importBtn.Click += ImportButton_Click;

        _exportBtn = UiStyle.CreateButton("导出…", primary: false);
        _exportBtn.Dock = DockStyle.Fill;
        _exportBtn.Margin = new Padding(0);
        _exportBtn.Click += ExportButton_Click;

        actionRow.Controls.Add(_removeBtn, 0, 0);
        actionRow.Controls.Add(_clearBtn, 1, 0);
        actionRow.Controls.Add(_importBtn, 3, 0);
        actionRow.Controls.Add(_exportBtn, 4, 0);

        body.Controls.Add(titleRow, 0, 0);
        body.Controls.Add(_list, 0, 1);
        body.Controls.Add(addRow, 0, 2);
        body.Controls.Add(actionRow, 0, 3);

        // ---- 底部状态栏 + 应用按钮 ----
        // 用两列的 TableLayoutPanel：左列状态文字（占满），右列固定 140 放“应用并生效”。
        // 各占各的格子就不会互相遮挡（之前用 Panel + Fill 标签时，标签会把同级按钮整个盖住）。
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 58,
            BackColor = UiStyle.Surface,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(16, 0, 16, 0),
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(UiStyle.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };

        _footerStatus = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = UiStyle.Muted,
            AutoEllipsis = true,
            Margin = new Padding(0),
            Text = string.Empty,
        };
        _applyBtn = UiStyle.CreateButton("应用并生效", primary: true);
        _applyBtn.Dock = DockStyle.Fill;
        _applyBtn.Margin = new Padding(8, 12, 0, 12); // 行高 58 − 上下各 12 → 按钮高 34
        _applyBtn.Click += async (_, _) => await ApplyAsync();

        footer.Controls.Add(_footerStatus, 0, 0);
        footer.Controls.Add(_applyBtn, 1, 0);

        // 注意停靠顺序：DefaultLayout 从 Controls 集合末尾往前停靠。
        // 所以最后加入的 footer 先占底部，然后 header 占顶部，_banner 占 header 下方，body 吃剩余空间。
        Controls.Add(body);
        Controls.Add(_banner);
        Controls.Add(header);
        Controls.Add(footer);

        UpdateApplyState();
    }

    /// <summary>把顶部的两个按钮贴到右边缘。</summary>
    private void LayoutHeaderButtons(Panel header)
    {
        _refreshBtn.Location = new Point(header.ClientSize.Width - 16 - _refreshBtn.Width, 21);
        _restoreBtn.Location = new Point(_refreshBtn.Left - 8 - _restoreBtn.Width, 21);
    }

    /// <summary>让“类型”列固定宽度，“条目”列占满剩余宽度。</summary>
    private void FitListColumns()
    {
        if (_list.Columns.Count < 2) return;
        var typeWidth = _list.LogicalToDeviceUnits(86);
        _list.Columns[1].Width = typeWidth;
        // 条目列必须把客户区塞满：自绘列头只画到最后一列为止，塞不满的话右侧会露出系统默认的白色空白区。
        // 竖向滚动条出现时 ClientSize 已经扣掉了滚动条宽度，不需要再减。
        var valueWidth = _list.ClientSize.Width - typeWidth;
        _list.Columns[0].Width = Math.Max(120, valueWidth);
    }

    // =====================================================================
    // 列表自绘（黑金主题：灰黑列头、金底黑字选中行）
    // =====================================================================

    /// <summary>列头：灰黑底、灰字，列之间画竖分隔线、底部画描边。</summary>
    private void List_DrawColumnHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        using (var bg = new SolidBrush(UiStyle.SurfaceAlt))
        {
            e.Graphics.FillRectangle(bg, e.Bounds);
        }
        using (var pen = new Pen(UiStyle.Border))
        {
            e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top + 6, e.Bounds.Right - 1, e.Bounds.Bottom - 6);
            e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        }
        var textBounds = new Rectangle(e.Bounds.Left + 8, e.Bounds.Top, e.Bounds.Width - 10, e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, e.Header!.Text, Font, textBounds, UiStyle.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }

    /// <summary>
    /// Details 视图下 DrawItem 负责整行底色（包括列宽之外的空白区），单元格文字由 DrawSubItem 画。
    /// </summary>
    private void List_DrawItem(object? sender, DrawListViewItemEventArgs e)
    {
        using var bg = new SolidBrush(e.Item!.Selected ? UiStyle.Accent : UiStyle.Surface);
        e.Graphics.FillRectangle(bg, e.Bounds);
    }

    /// <summary>单元格：选中行金底黑字；未选中时域名白字、类型列灰字。</summary>
    private void List_DrawSubItem(object? sender, DrawListViewSubItemEventArgs e)
    {
        var selected = e.Item!.Selected;
        using (var bg = new SolidBrush(selected ? UiStyle.Accent : UiStyle.Surface))
        {
            e.Graphics.FillRectangle(bg, e.Bounds);
        }
        var foreColor = selected ? UiStyle.OnAccent : e.ColumnIndex == 0 ? UiStyle.Text : UiStyle.Muted;
        var textBounds = new Rectangle(e.Bounds.Left + 8, e.Bounds.Top, e.Bounds.Width - 10, e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, e.SubItem!.Text, Font, textBounds, foreColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }

    // =====================================================================
    // 状态刷新
    // =====================================================================

    /// <summary>从磁盘重新读取状态并同步到界面（会丢弃界面上未应用的编辑）。</summary>
    private void LoadFromDisk(bool showErrorDialog)
    {
        try
        {
            _disk = SplitTunnelSettings.Load();
        }
        catch (Exception ex)
        {
            if (showErrorDialog)
            {
                UiDialog.Info(this, "读取设置失败",
                    "无法读取 WARP 的设置文件：\n" + SplitTunnelSettings.SettingsPath + "\n\n" + ex.Message);
            }
            return;
        }

        _rows.Clear();
        if (_disk.IsIncludeMode)
        {
            foreach (var host in _disk.IncludedHosts) _rows.Add(new WhitelistEntry(host, EntryValidator.Classify(host)));
            foreach (var ip in _disk.IncludedIps) _rows.Add(new WhitelistEntry(ip, EntryValidator.Classify(ip)));
        }

        RefreshList();
        UpdateModeUi();
        UpdateDirtyState();
    }

    private void RefreshList()
    {
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var row in _rows)
            {
                var item = new ListViewItem(row.Value);
                item.SubItems.Add(EntryValidator.KindDisplayName(row.Kind));
                _list.Items.Add(item);
            }
        }
        finally
        {
            _list.EndUpdate();
        }
        _countLabel.Text = $"共 {_rows.Count} 条";
        FitListColumns();
    }

    private void UpdateModeUi()
    {
        if (_disk.IsIncludeMode)
        {
            _modeValue.Text = "白名单（include）";
            _modeValue.ForeColor = UiStyle.Success;
            _banner.Visible = false;
        }
        else
        {
            _modeValue.Text = "黑名单（exclude）";
            _modeValue.ForeColor = UiStyle.Warning;
            _bannerLabel.Text = $"当前 WARP 是黑名单（exclude）模式（现有 {_disk.ExcludedCount} 条规则绕开 WARP），下面的白名单尚未生效；点击“应用并生效”会切换为白名单模式。";
            _banner.Visible = true;
        }
    }

    /// <summary>比较界面列表与磁盘白名单，更新 _dirty 与底部提示。</summary>
    private void UpdateDirtyState()
    {
        IEnumerable<string> saved = _disk.IsIncludeMode
            ? _disk.IncludedHosts.Concat(_disk.IncludedIps)
            : Enumerable.Empty<string>();
        var savedSet = new HashSet<string>(saved, StringComparer.OrdinalIgnoreCase);
        var currentSet = new HashSet<string>(_rows.Select(r => r.Value), StringComparer.OrdinalIgnoreCase);
        _dirty = !savedSet.SetEquals(currentSet);

        UpdateApplyState();

        if (_busy) return;
        if (_dirty)
        {
            if (_rows.Count == 0)
                SetFooter("白名单为空，至少添加一条后才能应用", UiStyle.Danger);
            else
                SetFooter("有未应用的更改 —— 点击“应用并生效”写入并重启 WARP 服务", UiStyle.Accent);
        }
        else
        {
            SetFooter("没有未应用的更改", UiStyle.Muted);
        }
    }

    private void UpdateApplyState()
    {
        // Flat 主按钮禁用时要手动换色（暗金灰底 + 灰字），交给 UiStyle 统一处理
        UiStyle.SetPrimaryEnabled(_applyBtn, !_busy && _dirty && _rows.Count > 0);
    }

    private void SetFooter(string text, Color color)
    {
        _footerStatus.Text = text;
        _footerStatus.ForeColor = color;
    }

    /// <summary>进入 / 退出忙碌状态：忙碌时锁住所有输入控件，避免流程中改状态。</summary>
    private void SetBusy(bool busy, string? message = null)
    {
        _busy = busy;
        _list.Enabled = !busy;
        _input.Enabled = !busy;
        _addBtn.Enabled = !busy;
        _removeBtn.Enabled = !busy;
        _clearBtn.Enabled = !busy;
        _importBtn.Enabled = !busy;
        _exportBtn.Enabled = !busy;
        _refreshBtn.Enabled = !busy;
        _restoreBtn.Enabled = !busy;
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        UpdateApplyState();
        if (busy && message != null) SetFooter(message, UiStyle.Muted);
    }

    private async Task RefreshWarpStatusAsync()
    {
        _statusValue.Text = "读取中…";
        _statusValue.ForeColor = UiStyle.Muted;
        var snapshot = await Task.Run(WarpCli.QueryStatus);
        if (IsDisposed) return;
        switch (snapshot.State)
        {
            case WarpConnectionState.Connected:
                _statusValue.Text = "已连接";
                _statusValue.ForeColor = UiStyle.Success;
                break;
            case WarpConnectionState.Disconnected:
                _statusValue.Text = string.IsNullOrWhiteSpace(snapshot.Detail) ? "已断开" : $"已断开（{snapshot.Detail}）";
                _statusValue.ForeColor = UiStyle.Muted;
                break;
            default:
                _statusValue.Text = "无法获取（" + snapshot.Detail + "）";
                _statusValue.ForeColor = UiStyle.Muted;
                break;
        }
    }

    // =====================================================================
    // 列表编辑
    // =====================================================================

    private void AddFromInput()
    {
        if (_busy) return;
        var v = EntryValidator.Validate(_input.Text);
        if (!v.IsValid)
        {
            SetFooter(v.Error ?? "输入不合法", UiStyle.Danger);
            return;
        }
        if (_rows.Any(r => string.Equals(r.Value, v.Normalized, StringComparison.OrdinalIgnoreCase)))
        {
            SetFooter("列表中已存在：" + v.Normalized, UiStyle.Warning);
            return;
        }
        _rows.Add(new WhitelistEntry(v.Normalized, v.Kind));
        _input.Clear();
        _input.Focus();
        RefreshList();
        UpdateDirtyState();
        _list.EnsureVisible(_list.Items.Count - 1);
    }

    private void RemoveSelected()
    {
        if (_busy || _list.SelectedIndices.Count == 0) return;
        // 从后往前删，避免下标错位
        var indices = _list.SelectedIndices.Cast<int>().OrderByDescending(i => i).ToList();
        foreach (var i in indices) _rows.RemoveAt(i);
        RefreshList();
        UpdateDirtyState();
    }

    private void ClearAll()
    {
        if (_busy || _rows.Count == 0) return;
        if (!UiDialog.Confirm(this, "清空白名单", $"确定清空全部 {_rows.Count} 条白名单条目？")) return;
        _rows.Clear();
        RefreshList();
        UpdateDirtyState();
    }

    // =====================================================================
    // 按钮事件
    // =====================================================================

    private async void RefreshButton_Click(object? sender, EventArgs e)
    {
        if (_busy) return;
        if (_dirty && !UiDialog.Confirm(this, "重新加载", "有未应用的更改，重新加载会丢弃这些更改。继续？")) return;
        LoadFromDisk(showErrorDialog: true);
        await RefreshWarpStatusAsync();
    }

    private async void RestoreButton_Click(object? sender, EventArgs e)
    {
        if (_busy) return;

        string? path;
        using (var picker = new BackupDialog())
        {
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            path = picker.SelectedBackup;
        }
        if (path is null) return;

        if (_dirty && !UiDialog.Confirm(this, "恢复备份", "界面里有未应用的更改，恢复备份会放弃它们。继续？")) return;
        if (!UiDialog.Confirm(this, "恢复备份",
                "将用这个备份覆盖当前 settings.json：\n" + path +
                "\n\n流程：备份当前配置 → 停止 CloudflareWARP 服务 → 写入备份 → 启动服务并校验。" +
                "\n当前 WARP 连接会中断。继续？")) return;

        SetBusy(true, "正在恢复备份…");
        var progress = new Progress<string>(t => SetFooter(t, UiStyle.Muted));
        try
        {
            var result = await Task.Run(() => WhitelistApplier.RestoreBackup(path, progress));
            SetBusy(false);
            LoadFromDisk(showErrorDialog: false);
            SetFooter("已恢复备份并生效；恢复前的配置备份在 " + result.BackupPath, UiStyle.Success);
            await RefreshWarpStatusAsync();
        }
        catch (Exception ex)
        {
            SetBusy(false);
            LoadFromDisk(showErrorDialog: false);
            SetFooter("恢复备份失败：" + ex.Message, UiStyle.Danger);
            UiDialog.Info(this, "恢复备份失败", ex.Message + "\n\n已尝试回滚到恢复前的配置。");
        }
    }

    private void ImportButton_Click(object? sender, EventArgs e)
    {
        if (_busy) return;
        using var dialog = new OpenFileDialog
        {
            Title = "导入白名单",
            Filter = WhitelistTextFile.FileFilter,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            var outcome = WhitelistTextFile.ReadForImport(dialog.FileName, _rows.Select(r => r.Value));
            var summary = outcome.Summary;
            if (outcome.Items.Count > 0)
            {
                _rows.AddRange(outcome.Items);
                RefreshList();
                UpdateDirtyState();
            }

            var sb = new StringBuilder();
            sb.Append($"已导入 {summary.Added} 条");
            if (summary.Duplicates > 0) sb.Append($"，跳过重复 {summary.Duplicates} 条");
            if (summary.InvalidLines.Count > 0)
            {
                sb.Append($"，忽略无效 {summary.InvalidLines.Count} 行：\n\n");
                sb.Append(string.Join("\n", summary.InvalidLines.Take(12)));
                if (summary.InvalidLines.Count > 12) sb.Append($"\n…另有 {summary.InvalidLines.Count - 12} 行未列出");
            }
            UiDialog.Info(this, "导入完成", sb.ToString());

            if (summary.Added > 0)
            {
                SetFooter($"已导入 {summary.Added} 条（未应用）", UiStyle.Accent);
            }
        }
        catch (Exception ex)
        {
            UiDialog.Info(this, "导入失败", ex.Message);
        }
    }

    private void ExportButton_Click(object? sender, EventArgs e)
    {
        if (_busy) return;
        using var dialog = new SaveFileDialog
        {
            Title = "导出白名单",
            Filter = WhitelistTextFile.FileFilter,
            FileName = "warp-whitelist.txt",
            DefaultExt = "txt",
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            var hosts = _rows.Where(r => r.Kind == EntryKind.Host).Select(r => r.Value);
            var ips = _rows.Where(r => r.Kind != EntryKind.Host).Select(r => r.Value);
            WhitelistTextFile.Export(dialog.FileName, hosts, ips);
            SetFooter("已导出到 " + dialog.FileName, UiStyle.Success);
        }
        catch (Exception ex)
        {
            UiDialog.Info(this, "导出失败", ex.Message);
        }
    }

    // =====================================================================
    // 应用并生效
    // =====================================================================

    private async Task ApplyAsync()
    {
        if (_busy) return;
        if (_rows.Count == 0)
        {
            SetFooter("白名单为空，至少添加一条后才能应用", UiStyle.Danger);
            return;
        }

        // 从黑名单切到白名单：原来的 exclude 规则会被替换，必须先说清楚
        if (!_disk.IsIncludeMode)
        {
            var ok = UiDialog.Confirm(this, "切换为白名单模式",
                "当前 WARP 处于黑名单（exclude）模式。\n\n应用后：\n" +
                "• WARP 切换为白名单（include）模式；\n" +
                $"• 现有 {_disk.ExcludedCount} 条黑名单规则会被下面的 {_rows.Count} 条白名单替换；\n" +
                "• 先自动备份 settings.json，再重启 CloudflareWARP 服务。\n\n继续？");
            if (!ok) return;
        }

        var hosts = _rows.Where(r => r.Kind == EntryKind.Host).Select(r => r.Value).ToList();
        var ips = _rows.Where(r => r.Kind != EntryKind.Host).Select(r => r.Value).ToList();

        SetBusy(true, "正在应用…");
        var progress = new Progress<string>(t => SetFooter(t, UiStyle.Muted));
        try
        {
            var result = await Task.Run(() => WhitelistApplier.ApplyWhitelist(hosts, ips, progress));
            SetBusy(false);
            LoadFromDisk(showErrorDialog: false); // 重新从磁盘读：此时应为 include 模式
            SetFooter($"已应用并生效（{hosts.Count} 个域名，{ips.Count} 个 IP/网段）；原配置备份在 {result.BackupPath}", UiStyle.Success);
            await RefreshWarpStatusAsync();
        }
        catch (Exception ex)
        {
            SetBusy(false);
            LoadFromDisk(showErrorDialog: false);
            SetFooter("应用失败：" + ex.Message, UiStyle.Danger);
            UiDialog.Info(this, "应用失败", ex.Message + "\n\n已尝试回滚到应用前的配置。");
        }
    }
}
