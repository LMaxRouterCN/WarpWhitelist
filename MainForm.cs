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
    private ThemeCheckBox _pairCheck = null!;
    private Button _addBtn = null!;
    private Button _removeBtn = null!;
    private Button _clearBtn = null!;
    private Button _flushDnsBtn = null!;
    private Button _importBtn = null!;
    private Button _exportBtn = null!;
    private Button _applyBtn = null!;
    private Button _refreshBtn = null!;
    private Button _restoreBtn = null!;
    private Button _sniffBtn = null!;
    private Label _countLabel = null!;
    private Label _footerStatus = null!;
    private ContextMenuStrip _listMenu = null!;
    private ToolStripMenuItem _menuUpgrade = null!;
    private ToolStripMenuItem _menuRemove = null!;
    private PasteInterceptor? _pasteHook;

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

        // ---- 顶部状态区：模式 + WARP 状态 + 右侧 [嗅探域名…][恢复备份…][刷新] ----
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

        _sniffBtn = UiStyle.CreateButton("嗅探域名…", primary: false);
        _sniffBtn.Size = new Size(104, 28);
        _sniffBtn.Click += SniffButton_Click;

        header.Controls.Add(modeCaption);
        header.Controls.Add(_modeValue);
        header.Controls.Add(statusCaption);
        header.Controls.Add(_statusValue);
        header.Controls.Add(_refreshBtn);
        header.Controls.Add(_restoreBtn);
        header.Controls.Add(_sniffBtn);
        // 右侧三个按钮跟随窗口宽度（用 Resize 事件定位，避免 Anchor 依赖初始宽度）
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

        // ---- 主体：标题行 / 列表 / 输入行 / 补齐选项行 / 操作行 ----
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = UiStyle.Bg,
            Padding = new Padding(16, 12, 16, 8),
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));        // 0 标题 + 计数
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // 1 列表
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));    // 2 输入行
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));    // 3 “补齐根域 + 通配”选项行
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));    // 4 操作行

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
            Text = "白名单条目（只有这些域名 / 通配域名 / IP 段走 WARP 隧道，其余流量直连）",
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
        _list = new BufferedListView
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
        // 列宽由 FitListColumns 统一托管（条目列吃满剩余宽度）：禁止手动拖列头分隔线，
        // 否则两列总宽小于控件宽度时，最后一列右侧会露出一块系统默认的白色空白区。
        // 注意 WinForms 的取消语义：Cancel 之后会在 HDN_ENDTRACK 把 e.NewWidth 当作最终列宽写回去，
        // 只设 Cancel 不改 NewWidth 等于把拖出来的宽度原样应用，所以必须把 NewWidth 钉回当前宽度才是真禁止。
        _list.ColumnWidthChanging += (_, e) =>
        {
            e.NewWidth = _list.Columns[e.ColumnIndex].Width;
            e.Cancel = true;
        };
        // 黑金主题下系统自带的蓝底选中色不搭，整表自绘（列头 / 整行底色 / 单元格文字都在 DrawSubItem 里画，
        // 不挂 DrawItem，原因见 List_DrawSubItem 的注释）
        _list.OwnerDraw = true;
        _list.DrawColumnHeader += List_DrawColumnHeader;
        _list.DrawSubItem += List_DrawSubItem;
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete)
            {
                RemoveSelected();
                e.Handled = true;
            }
        };
        // 右键：点在未选中的行上时先把它选中（保持多选），然后弹深色菜单
        _list.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            var hit = _list.HitTest(e.Location);
            if (hit.Item != null && !hit.Item.Selected)
            {
                _list.SelectedItems.Clear();
                hit.Item.Selected = true;
            }
        };
        _menuUpgrade = new ToolStripMenuItem("补齐根域 + 通配（*.根域）");
        _menuUpgrade.Click += (_, _) => UpgradeSelectedToRootPairs();
        _menuRemove = new ToolStripMenuItem("移除所选");
        _menuRemove.Click += (_, _) => RemoveSelected();
        _listMenu = UiStyle.CreateContextMenu();
        _listMenu.Items.Add(_menuUpgrade);
        _listMenu.Items.Add(new ToolStripSeparator());
        _listMenu.Items.Add(_menuRemove);
        _listMenu.Opening += (_, _) =>
        {
            var selected = GetSelectedEntries();
            _menuRemove.Enabled = !_busy && selected.Count > 0;
            _menuUpgrade.Enabled = !_busy && selected.Any(r => WhitelistPlanner.BuildRootPair(r).Count > 0);
        };
        _list.ContextMenuStrip = _listMenu;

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
            PlaceholderText = "输入域名、IP、CIDR，或粘贴链接（支持 *.example.com 通配；可一次粘贴多条）",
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
        _input.TextChanged += (_, _) => UpdatePairPreview();
        // 单行 TextBox 默认粘贴多行文本会把换行吞掉，这里装个消息钩子：剪贴板里是“多条条目”时整段批量添加
        _input.HandleCreated += (_, _) =>
        {
            _pasteHook?.ReleaseHandle();
            _pasteHook = new PasteInterceptor(_input, HandlePastedText);
            _pasteHook.AssignHandle(_input.Handle);
        };

        _addBtn = UiStyle.CreateButton("添加", primary: false);
        _addBtn.Dock = DockStyle.Fill;
        _addBtn.Margin = new Padding(0, 1, 0, 3);
        _addBtn.Click += (_, _) => AddFromInput();

        addRow.Controls.Add(_input, 0, 0);
        addRow.Controls.Add(_addBtn, 1, 0);

        // 行 3：“补齐根域 + 通配”复选框：勾上后，输入的域名会展开成 根域 + *.根域 两条（输入框里实时预览）
        _pairCheck = new ThemeCheckBox
        {
            AutoSize = true,
            Checked = true,                     // 默认开启：输入 www.pixiv.net 直接补齐成 pixiv.net + *.pixiv.net
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 2, 0, 4),
        };
        _pairCheck.CheckedChanged += (_, _) => UpdatePairPreview();

        // 行 4：删除选中 / 清空 …… 清 DNS 缓存 / 导入 / 导出
        var actionRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1, Margin = new Padding(0, 6, 0, 0) };
        actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
        actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 78));
        actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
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

        _flushDnsBtn = UiStyle.CreateButton("清 DNS 缓存", primary: false);
        _flushDnsBtn.Dock = DockStyle.Fill;
        _flushDnsBtn.Margin = new Padding(0, 0, 8, 0);
        _flushDnsBtn.Click += FlushDnsButton_Click;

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
        actionRow.Controls.Add(_flushDnsBtn, 3, 0);
        actionRow.Controls.Add(_importBtn, 4, 0);
        actionRow.Controls.Add(_exportBtn, 5, 0);

        body.Controls.Add(titleRow, 0, 0);
        body.Controls.Add(_list, 0, 1);
        body.Controls.Add(addRow, 0, 2);
        body.Controls.Add(_pairCheck, 0, 3);
        body.Controls.Add(actionRow, 0, 4);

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
        UpdatePairPreview();
    }

    /// <summary>把顶部的三个按钮贴到右边缘。</summary>
    private void LayoutHeaderButtons(Panel header)
    {
        _refreshBtn.Location = new Point(header.ClientSize.Width - 16 - _refreshBtn.Width, 21);
        _restoreBtn.Location = new Point(_refreshBtn.Left - 8 - _restoreBtn.Width, 21);
        _sniffBtn.Location = new Point(_restoreBtn.Left - 8 - _sniffBtn.Width, 21);
    }

    /// <summary>让“类型”列固定宽度，“条目”列占满剩余宽度。</summary>
    private void FitListColumns()
    {
        if (_list.Columns.Count < 2) return;
        var typeWidth = _list.LogicalToDeviceUnits(86);
        _list.Columns[1].Width = typeWidth;
        // 条目列必须把客户区塞满：自绘列头只画到最后一列为止，塞不满的话右侧会露出系统默认的白色空白区。
        // 竖向滚动条出现时 ClientSize 已经扣掉了滚动条宽度，不需要再减；
        // 但要再留 1px 余量：两列总宽刚好等于客户区宽度时 ListView 仍判定内容超宽，底部会多出一条系统浅灰的横向滚动条。
        var valueWidth = _list.ClientSize.Width - typeWidth - 1;
        _list.Columns[0].Width = Math.Max(120, valueWidth);
        // 列宽是程序改的，ListView 不会自动重算滚动条状态：显式收掉可能残留的横向滚动条（内容确实已经装得下）
        if (_list.IsHandleCreated) Native.HideHorizontalScrollBar(_list.Handle);
    }

    // =====================================================================
    // 列表自绘（黑金主题：灰黑列头、金底黑字选中行）
    // =====================================================================

    /// <summary>列头：灰黑底、灰字，列之间画竖分隔线、底部画描边。</summary>
    private void List_DrawColumnHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        // 最后一列右侧留了 1px 余量（避免弹出横向滚动条），自绘底色要顺手把这 1px 也盖住，不然列头右缘会露系统底色
        var fillBounds = e.Bounds;
        if (e.ColumnIndex == _list.Columns.Count - 1)
        {
            fillBounds.Width = Math.Max(e.Bounds.Width, _list.ClientSize.Width - e.Bounds.Left);
        }
        using (var bg = new SolidBrush(UiStyle.SurfaceAlt))
        {
            e.Graphics.FillRectangle(bg, fillBounds);
        }
        using (var pen = new Pen(UiStyle.Border))
        {
            e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top + 6, e.Bounds.Right - 1, e.Bounds.Bottom - 6);
            e.Graphics.DrawLine(pen, fillBounds.Left, fillBounds.Bottom - 1, fillBounds.Right, fillBounds.Bottom - 1);
        }
        var textBounds = new Rectangle(e.Bounds.Left + 8, e.Bounds.Top, e.Bounds.Width - 10, e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, e.Header!.Text, Font, textBounds, UiStyle.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }

    /// <summary>
    /// 单元格自绘入口。
    /// 真实触发规律（已用真鼠标实测）：完整重绘时一行依次触发 DrawItem → DrawSubItem(列0) → DrawSubItem(列1)…；
    /// 但鼠标移到某一行时，WinForms 只为那一行触发 DrawItem + DrawSubItem(列0)，后面的列不会再触发。
    /// 所以：不挂 DrawItem；第 0 列触发时把整行（底色 + 所有列的文字）一次性画完，
    /// 其余列触发时照同一套逻辑重画自己那一格即可（完整重绘时会把同一像素再画一遍，结果一致）。
    /// </summary>
    private void List_DrawSubItem(object? sender, DrawListViewSubItemEventArgs e)
    {
        if (e.ColumnIndex == 0)
        {
            // 第 0 列负责整行：悬停重绘只来这一下，必须连“类型”列的文字一起补齐
            DrawListRow(e.Graphics, e.Item!, e.Bounds.Top, e.Bounds.Height);
            return;
        }
        DrawListCell(e.Graphics, e.Item!, e.ColumnIndex, e.Bounds, e.Item!.Selected);
    }

    /// <summary>画一整行：底色铺到控件右缘（盖住最后一列右侧的 1px 余量），再逐列画文字。</summary>
    private void DrawListRow(Graphics g, ListViewItem item, int top, int height)
    {
        var selected = item.Selected;
        using (var bg = new SolidBrush(selected ? UiStyle.Accent : UiStyle.Surface))
        {
            g.FillRectangle(bg, new Rectangle(0, top, _list.ClientSize.Width, height));
        }
        var x = 0;
        for (var i = 0; i < _list.Columns.Count; i++)
        {
            var width = _list.Columns[i].Width;
            // 最后一列延伸到客户区右缘，不留缝
            if (i == _list.Columns.Count - 1) width = Math.Max(width, _list.ClientSize.Width - x);
            DrawListCell(g, item, i, new Rectangle(x, top, width, height), selected);
            x += width;
        }
    }

    /// <summary>画单个单元格：底色 + 文字（选中行金底黑字；未选中时条目列白字、类型列灰字）。</summary>
    private void DrawListCell(Graphics g, ListViewItem item, int columnIndex, Rectangle bounds, bool selected)
    {
        using (var bg = new SolidBrush(selected ? UiStyle.Accent : UiStyle.Surface))
        {
            g.FillRectangle(bg, bounds);
        }
        var text = columnIndex < item.SubItems.Count ? item.SubItems[columnIndex].Text : string.Empty;
        var foreColor = selected ? UiStyle.OnAccent : columnIndex == 0 ? UiStyle.Text : UiStyle.Muted;
        var textBounds = new Rectangle(bounds.Left + 8, bounds.Top, bounds.Width - 10, bounds.Height);
        TextRenderer.DrawText(g, text, Font, textBounds, foreColor,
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
        _flushDnsBtn.Enabled = !busy;
        _importBtn.Enabled = !busy;
        _exportBtn.Enabled = !busy;
        _refreshBtn.Enabled = !busy;
        _restoreBtn.Enabled = !busy;
        _sniffBtn.Enabled = !busy;
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        UpdateApplyState();
        UpdatePairPreview(); // 里面按 _busy 决定复选框是否可用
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
    // 输入解析与添加
    // =====================================================================

    /// <summary>把一段文本按空白（空格 / 换行 / 制表符）拆成若干原始条目。</summary>
    private static List<string> SplitTokens(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();
        return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    /// <summary>
    /// 把若干原始 token 校验并展开成候选条目。
    /// pair=true 时，域名 / 通配域名会展开成“根域 + *.根域”（推不出根域的退回原条目）；IP / 网段原样保留。
    /// 返回：候选条目 + 每个无效 token 的说明。
    /// </summary>
    private static (List<WhitelistEntry> Candidates, List<string> Errors) BuildCandidates(IEnumerable<string> tokens, bool pair)
    {
        var candidates = new List<WhitelistEntry>();
        var errors = new List<string>();
        foreach (var token in tokens)
        {
            var v = EntryValidator.Validate(token);
            if (!v.IsValid)
            {
                errors.Add($"{token}（{v.Error}）");
                continue;
            }
            var entry = new WhitelistEntry(v.Normalized, v.Kind);
            if (pair && EntryCoverage.IsHostLike(entry.Kind))
            {
                var expanded = WhitelistPlanner.BuildRootPair(entry);
                if (expanded.Count > 0)
                {
                    candidates.AddRange(expanded);
                    continue;
                }
            }
            candidates.Add(entry);
        }
        return (candidates, errors);
    }

    /// <summary>
    /// 刷新“补齐根域 + 通配”复选框：根据输入框当前内容实时预览——勾上之后到底会添加哪几条。
    /// 输入不是域名（IP / 网段 / 空 / 无效）时复选框置灰。
    /// </summary>
    private void UpdatePairPreview()
    {
        var tokens = SplitTokens(_input.Text);
        var pairValues = new List<string>();
        var pairable = false;
        foreach (var token in tokens)
        {
            var v = EntryValidator.Validate(token);
            if (!v.IsValid || !EntryCoverage.IsHostLike(v.Kind)) continue;
            var pair = WhitelistPlanner.BuildRootPair(new WhitelistEntry(v.Normalized, v.Kind));
            if (pair.Count == 0) continue;
            pairable = true;
            pairValues.AddRange(pair.Select(e => e.Value));
        }

        _pairCheck.Enabled = !_busy && pairable;
        if (!pairable)
        {
            _pairCheck.Text = tokens.Count == 0
                ? "补齐根域 + 通配（*.根域）：输入域名后这里会显示将添加的内容"
                : "补齐根域 + 通配（*.根域）：仅适用于域名，IP / 网段不展开";
        }
        else if (!_pairCheck.Checked)
        {
            _pairCheck.Text = "补齐根域 + 通配：已关闭，将原样添加输入的域名";
        }
        else
        {
            var distinct = pairValues.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var preview = distinct.Count <= 4 ? string.Join("、", distinct) : $"{distinct.Count} 条（根域 + *.根域）";
            _pairCheck.Text = "补齐根域 + 通配：将添加 " + preview;
        }
        _pairCheck.Invalidate();
    }

    /// <summary>点“添加”或按回车：校验输入框里的 token 并批量并入列表。</summary>
    private void AddFromInput()
    {
        if (_busy) return;
        var tokens = SplitTokens(_input.Text);
        if (tokens.Count == 0)
        {
            SetFooter("请输入域名、IP 或 IP 网段", UiStyle.Danger);
            return;
        }
        var (candidates, errors) = BuildCandidates(tokens, pair: _pairCheck.Checked);
        if (candidates.Count > 0)
        {
            // 有能处理的就先把输入框清空（全无效时保留原文，方便改）
            _input.Clear();
            _input.Focus();
            UpdatePairPreview();
        }
        ApplyCandidates(candidates, errors);
    }

    /// <summary>输入框里粘贴了多条条目（由 PasteInterceptor 从剪贴板转过来）：整段批量添加，不经过输入框。</summary>
    private void HandlePastedText(string text)
    {
        if (_busy || IsDisposed) return;
        var tokens = SplitTokens(text);
        if (tokens.Count == 0) return;
        var (candidates, errors) = BuildCandidates(tokens, pair: _pairCheck.Checked);
        ApplyCandidates(candidates, errors);
    }

    /// <summary>
    /// 把一批候选条目真正并入列表：去重 / 覆盖判定 →（必要时）询问是否移除会被新通配条目覆盖的旧条目 →
    /// 改动列表 → 底部给摘要。输入框添加、批量粘贴、右键“补齐根域 + 通配”、嗅探器结果都走这里，规则统一。
    /// </summary>
    private void ApplyCandidates(IReadOnlyList<WhitelistEntry> candidates, IReadOnlyList<string> errors)
    {
        if (candidates.Count == 0)
        {
            var msg = errors.Count > 0
                ? "无法添加：" + string.Join("；", errors.Take(3)) + (errors.Count > 3 ? $" 等 {errors.Count} 条" : string.Empty)
                : "没有可添加的条目";
            SetFooter(msg, UiStyle.Danger);
            return;
        }

        var plan = WhitelistPlanner.Plan(_rows, candidates);

        // 新通配条目会把已有条目罩住时，明确问一句要不要顺手清掉那些变得冗余的旧条目
        var removeSuperseded = false;
        if (plan.Superseded.Count > 0)
        {
            var names = string.Join("、", plan.Superseded.Take(6).Select(e => e.Value))
                        + (plan.Superseded.Count > 6 ? $" 等 {plan.Superseded.Count} 条" : string.Empty);
            removeSuperseded = UiDialog.Confirm(this, "清理被覆盖的条目",
                $"新添加的通配条目会覆盖以下已有条目：\n{names}\n\n是否移除这些已变得冗余的旧条目？");
        }

        var changed = false;
        if (plan.ToAdd.Count > 0)
        {
            _rows.AddRange(plan.ToAdd);
            changed = true;
        }
        if (removeSuperseded && plan.Superseded.Count > 0)
        {
            var removeSet = new HashSet<string>(plan.Superseded.Select(e => e.Value), StringComparer.OrdinalIgnoreCase);
            // 防御：只删“确实被新加通配条目覆盖、且不是本批新加条目”的旧行
            var addedSet = new HashSet<string>(plan.ToAdd.Select(e => e.Value), StringComparer.OrdinalIgnoreCase);
            _rows.RemoveAll(r => removeSet.Contains(r.Value) && !addedSet.Contains(r.Value));
            changed = true;
        }

        if (changed)
        {
            RefreshList();
            UpdateDirtyState();
            if (plan.ToAdd.Count > 0) _list.EnsureVisible(_list.Items.Count - 1);
        }

        // 底部摘要
        var parts = new List<string>();
        if (plan.ToAdd.Count > 0)
        {
            var added = string.Join("、", plan.ToAdd.Take(4).Select(e => e.Value))
                        + (plan.ToAdd.Count > 4 ? $" 等 {plan.ToAdd.Count} 条" : string.Empty);
            parts.Add("已添加：" + added);
        }
        if (removeSuperseded && plan.Superseded.Count > 0) parts.Add($"移除被覆盖的旧条目 {plan.Superseded.Count} 条");
        foreach (var group in plan.Skipped.GroupBy(s => s.Outcome))
        {
            if (group.Key == CandidateOutcome.Duplicate)
                parts.Add("已存在：" + string.Join("、", group.Take(3).Select(s => s.Entry.Value)));
            else
                parts.Add(string.Join("、", group.Take(3).Select(s => $"{s.Entry.Value}（已被 {s.CoveredBy} 覆盖）")));
        }
        if (errors.Count > 0)
            parts.Add("无效：" + string.Join("；", errors.Take(2)) + (errors.Count > 2 ? "…" : string.Empty));

        if (parts.Count == 0)
        {
            SetFooter("没有可添加的条目", UiStyle.Warning);
            return;
        }

        // 颜色：有新增 → 金（提示未应用）；有跳过 → 橙；只剩错误 → 红
        var color = plan.ToAdd.Count > 0 ? UiStyle.Accent : (plan.Skipped.Count > 0 ? UiStyle.Warning : UiStyle.Danger);
        SetFooter(string.Join("；", parts), color);
    }

    /// <summary>列表里当前选中的行（按列表顺序）。</summary>
    private List<WhitelistEntry> GetSelectedEntries()
    {
        var list = new List<WhitelistEntry>();
        foreach (int i in _list.SelectedIndices)
        {
            if (i >= 0 && i < _rows.Count) list.Add(_rows[i]);
        }
        return list;
    }

    /// <summary>
    /// 右键“补齐根域 + 通配”：对选中的域名 / 通配条目求根域，生成 根域 + *.根域 候选，走统一添加流程
    /// （新通配条目覆盖掉的旧条目会弹确认框问要不要移除，所以“升级 www.pixiv.net”就是选它点一下）。
    /// </summary>
    private void UpgradeSelectedToRootPairs()
    {
        if (_busy) return;
        var selected = GetSelectedEntries();
        if (selected.Count == 0) return;

        var candidates = new List<WhitelistEntry>();
        var unpairable = 0;
        foreach (var row in selected)
        {
            var pair = WhitelistPlanner.BuildRootPair(row);
            if (pair.Count == 0)
            {
                unpairable++;
                continue;
            }
            candidates.AddRange(pair);
        }
        if (candidates.Count == 0)
        {
            SetFooter("所选条目推不出根域：只有域名 / 通配域名可以，IP、网段和公共后缀不行", UiStyle.Warning);
            return;
        }
        var errors = unpairable > 0 ? new[] { $"{unpairable} 条不是域名，未处理" } : Array.Empty<string>();
        ApplyCandidates(candidates, errors);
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
            var flushed = DnsCache.Flush();
            SetFooter("已恢复备份并生效" + (flushed ? "，已清空 DNS 缓存" : "（清空 DNS 缓存失败）") + "；恢复前的配置备份在 " + result.BackupPath, UiStyle.Success);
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
            // 域名列里也包含通配域名（*.example.com），它们同样写在 included_hosts 里
            var hosts = _rows.Where(r => EntryCoverage.IsHostLike(r.Kind)).Select(r => r.Value);
            var ips = _rows.Where(r => !EntryCoverage.IsHostLike(r.Kind)).Select(r => r.Value);
            WhitelistTextFile.Export(dialog.FileName, hosts, ips);
            SetFooter("已导出到 " + dialog.FileName, UiStyle.Success);
        }
        catch (Exception ex)
        {
            UiDialog.Info(this, "导出失败", ex.Message);
        }
    }

    /// <summary>“清 DNS 缓存”：手动清一次系统解析缓存（改了白名单没生效、域名规则不灵的时候点它）。</summary>
    private void FlushDnsButton_Click(object? sender, EventArgs e)
    {
        if (_busy) return;
        if (DnsCache.Flush())
            SetFooter("已清空系统 DNS 缓存（已打开的浏览器页面如果缓存了旧解析，还需要重启浏览器）", UiStyle.Success);
        else
            SetFooter("清空 DNS 缓存失败", UiStyle.Danger);
    }

    /// <summary>“嗅探域名…”：打开 DNS 缓存嗅探框，把勾选的候选条目交给统一添加流程。</summary>
    private void SniffButton_Click(object? sender, EventArgs e)
    {
        if (_busy) return;
        using var dialog = new SnifferDialog(_rows.ToList());
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.SelectedEntries.Count > 0)
        {
            ApplyCandidates(dialog.SelectedEntries, Array.Empty<string>());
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

        var hosts = _rows.Where(r => EntryCoverage.IsHostLike(r.Kind)).Select(r => r.Value).ToList();
        var ips = _rows.Where(r => !EntryCoverage.IsHostLike(r.Kind)).Select(r => r.Value).ToList();

        SetBusy(true, "正在应用…");
        var progress = new Progress<string>(t => SetFooter(t, UiStyle.Muted));
        try
        {
            var result = await Task.Run(() => WhitelistApplier.ApplyWhitelist(hosts, ips, progress));
            SetBusy(false);
            LoadFromDisk(showErrorDialog: false); // 重新从磁盘读：此时应为 include 模式
            // 域名 / 通配规则靠“解析时把结果插进路由表”实现，旧缓存会让新规则不生效，所以应用后立刻清一次 DNS 缓存
            var flushed = DnsCache.Flush();
            SetFooter($"已应用并生效（{hosts.Count} 个域名/通配，{ips.Count} 个 IP/网段）{(flushed ? "，已清空 DNS 缓存" : "，但清空 DNS 缓存失败")}；原配置备份在 {result.BackupPath}", UiStyle.Success);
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

    /// <summary>双缓冲 ListView：OwnerDraw 整行自绘时避免鼠标扫过闪烁（WinForms 文档对这种用法的建议）。</summary>
    private sealed class BufferedListView : ListView
    {
        public BufferedListView()
        {
            DoubleBuffered = true;
        }
    }

    // =====================================================================
    // 输入框粘贴拦截
    // =====================================================================

    /// <summary>
    /// 输入框的粘贴拦截器：单行 TextBox 粘贴多行文本时换行会被吞掉，所以当剪贴板里是“多条条目”时
    /// 不走默认粘贴，而是整段交给主窗口批量添加（HandlePastedText）；只有一条时保持默认粘贴行为。
    /// </summary>
    private sealed class PasteInterceptor : NativeWindow
    {
        private const int WM_PASTE = 0x0302;
        private readonly Control _owner;
        private readonly Action<string> _onMultiTokenPaste;

        public PasteInterceptor(Control owner, Action<string> onMultiTokenPaste)
        {
            _owner = owner;
            _onMultiTokenPaste = onMultiTokenPaste;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_PASTE)
            {
                string? text = null;
                try
                {
                    if (Clipboard.ContainsText()) text = Clipboard.GetText();
                }
                catch
                {
                    // 剪贴板被别的进程占着：直接走默认粘贴
                }
                if (text != null && SplitTokens(text).Count > 1)
                {
                    // 多条：拦下默认粘贴（单行文本框会把换行吞掉），排到 UI 消息队列里批量处理
                    // （WndProc 里直接弹确认框不安全，BeginInvoke 回来时已经在正常消息循环里）
                    var payload = text;
                    _owner.BeginInvoke(new Action(() => _onMultiTokenPaste(payload)));
                    return;
                }
            }
            base.WndProc(ref m);
        }
    }
}
