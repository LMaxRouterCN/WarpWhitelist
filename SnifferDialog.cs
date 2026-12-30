using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using WarpWhitelist.Core;

namespace WarpWhitelist;

/// <summary>
/// 域名嗅探框：盯住系统 DNS 解析缓存，把还没被白名单覆盖的域名列出来，勾选后给出建议条目（根域 + *.根域）。
/// 用途是发现跨根域的第三方资源域名（比如 pixiv 的图床 i.pximg.net → pximg.net），这类域名通配主域罩不到。
/// 这里只负责“发现 + 选择”，真正并入列表仍然交给主窗口的 ApplyCandidates（同一套去重 / 覆盖规则）。
/// 轮询调度放在对话框这一层（Timer），查询本身是 DnsCache.EnumerateDomains（后台线程执行）。
/// </summary>
public sealed class SnifferDialog : Form
{
    /// <summary>主窗口当前列表的快照，用来过滤已被白名单（含通配）覆盖的域名。</summary>
    private readonly IReadOnlyList<WhitelistEntry> _whitelist;

    /// <summary>轮询定时器：只在对话框这一层做调度，间隔 500ms。</summary>
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };

    /// <summary>全部候选（key = 域名，不区分大小写）。</summary>
    private readonly Dictionary<string, SniffItem> _candidates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>用户手动“清空列表”丢掉过的域名：本次对话框会话里不再列出来。</summary>
    private readonly HashSet<string> _dismissed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>当前勾选的域名集合（重建列表时用来恢复勾选状态）。</summary>
    private readonly HashSet<string> _checkedDomains = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>开始嗅探那一刻系统缓存里已有的域名：不在基准里的才算“新增”。</summary>
    private HashSet<string> _baseline = new(StringComparer.OrdinalIgnoreCase);

    private bool _sniffing;     // 嗅探进行中
    private bool _everStarted;  // 是否点过“开始嗅探”
    private bool _polling;      // 上一次轮询任务还没回来就跳过这一拍

    // ---------- 控件 ----------
    private Label _hint = null!;
    private Button _toggleBtn = null!;
    private Button _checkNewBtn = null!;
    private Button _clearBtn = null!;
    private Label _status = null!;
    // 注意：不能用 CheckedListBox——它在 .NET 里会把 DrawMode 强行改回 Normal，自绘（黑金主题）不生效；
    // 这里改用普通 ListBox + OwnerDrawFixed，勾选状态完全由 _checkedDomains 维护并在 DrawItem 里画方框。
    private ListBox _list = null!;
    private Button _addBtn = null!;
    private Button _closeBtn = null!;
    private Font _boldFont = null!;

    /// <summary>一条候选：域名、是否开始嗅探之后才出现的、建议添加的条目。</summary>
    private sealed class SniffItem
    {
        public required string Domain { get; init; }
        public required bool IsNew { get; init; }
        public required IReadOnlyList<WhitelistEntry> Suggested { get; init; }

        /// <summary>建议条目的展示文本，如 "pximg.net + *.pximg.net"。</summary>
        public string SuggestionText => string.Join(" + ", Suggested.Select(e => e.Value));
    }

    /// <summary>用户点“添加勾选”确认的条目（可能有重复 / 已被覆盖，交给主窗口统一判定）。</summary>
    public List<WhitelistEntry> SelectedEntries { get; } = new();

    public SnifferDialog(IReadOnlyList<WhitelistEntry> whitelist)
    {
        _whitelist = whitelist;

        Text = "嗅探域名（DNS 缓存）";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(740, 508);
        BackColor = UiStyle.Surface;
        Font = UiStyle.BaseFont();
        AutoScaleMode = AutoScaleMode.Dpi;
        _boldFont = new Font(Font, FontStyle.Bold);

        _hint = new Label
        {
            Text = "点“开始嗅探”会先清空系统 DNS 缓存，再到浏览器按 Ctrl+F5 强刷页面。\n" +
                   "浏览器自身也有 DNS 缓存，普通刷新不一定重新查询；新解析出的域名会以金色“新增”置顶。\n" +
                   "开“安全 DNS（DoH）”会绕过 WARP，规则不生效且抓不到；“已有缓存”是开始前就在缓存里的。",
            AutoSize = false,
            Bounds = new Rectangle(16, 8, 708, 62),
            ForeColor = UiStyle.Muted,
        };

        _toggleBtn = UiStyle.CreateButton("开始嗅探", primary: true);
        _toggleBtn.SetBounds(16, 74, 104, 30);
        _toggleBtn.Click += async (_, _) => await ToggleAsync();

        _checkNewBtn = UiStyle.CreateButton("勾选新增项", primary: false);
        _checkNewBtn.SetBounds(128, 74, 108, 30);
        _checkNewBtn.Click += (_, _) => CheckAllNew();

        _clearBtn = UiStyle.CreateButton("清空列表", primary: false);
        _clearBtn.SetBounds(244, 74, 92, 30);
        _clearBtn.Click += (_, _) => ClearList();

        _status = new Label
        {
            Text = "未开始",
            AutoSize = false,
            Bounds = new Rectangle(350, 74, 374, 30),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = UiStyle.Muted,
            AutoEllipsis = true,
        };

        _list = new ListBox
        {
            Bounds = new Rectangle(16, 110, 708, 338),
            IntegralHeight = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = UiStyle.Bg,
            ForeColor = UiStyle.Text,
            HorizontalScrollbar = true,
            DrawMode = DrawMode.OwnerDrawFixed,
            SelectionMode = SelectionMode.One, // 仅为了能用方向键 + 空格切换勾选；选中态不画高亮
        };
        _list.ItemHeight = _list.LogicalToDeviceUnits(24);
        _list.DrawItem += List_DrawItem;
        _list.MouseDown += List_MouseDown;  // 左键点整行切换勾选
        _list.KeyDown += List_KeyDown;      // 空格切换当前行的勾选

        _closeBtn = UiStyle.CreateButton("关闭", primary: false);
        _closeBtn.SetBounds(16 + 708 - 88, 462, 88, 30);
        _closeBtn.DialogResult = DialogResult.Cancel;

        _addBtn = UiStyle.CreateButton("添加勾选（0）", primary: true);
        _addBtn.SetBounds(_closeBtn.Left - 8 - 140, 462, 140, 30);
        UiStyle.SetPrimaryEnabled(_addBtn, false);
        _addBtn.Click += (_, _) => AcceptChecked();

        Controls.AddRange(new Control[] { _hint, _toggleBtn, _checkNewBtn, _clearBtn, _status, _list, _addBtn, _closeBtn });
        CancelButton = _closeBtn;

        _timer.Tick += Timer_Tick;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.DisableRoundedCorners(Handle);
        Native.UseDarkTitleBar(Handle);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Stop();
        _timer.Dispose();
        _boldFont.Dispose();
        base.OnFormClosed(e);
    }

    // =====================================================================
    // 嗅探流程
    // =====================================================================

    /// <summary>点“开始嗅探 / 停止嗅探”的总开关。</summary>
    private async Task ToggleAsync()
    {
        if (_sniffing)
        {
            StopSniffing();
            return;
        }

        // 先清一次系统 DNS 缓存：否则刚在浏览器里访问过的域名已经躺在缓存里，会被归成“已有缓存”沉到列表底下，
        // 看着就像“抓不到”；清掉之后浏览器（强刷 / 重启后）发起的查询都会作为“新增”被抓到。
        // 清缓存失败不阻塞嗅探流程。
        try { DnsCache.Flush(); } catch { /* 忽略，继续嗅探 */ }

        // 拿基准：开始那一刻缓存里已有的域名不算“新增”（仍会作为“已有缓存”候选列出来）
        _toggleBtn.Enabled = false;
        _toggleBtn.Text = "准备中…";
        try
        {
            _baseline = await Task.Run(DnsCache.EnumerateDomains);
        }
        finally
        {
            _toggleBtn.Enabled = true;
        }
        if (IsDisposed) return;

        _everStarted = true;
        _sniffing = true;
        _toggleBtn.Text = "停止嗅探";
        _timer.Start();
        ProcessSnapshot(_baseline);
        UpdateStatus();
    }

    /// <summary>停止嗅探（列表保留，仍然可以勾选添加）。</summary>
    private void StopSniffing()
    {
        _sniffing = false;
        _timer.Stop();
        _toggleBtn.Text = "开始嗅探";
        UpdateStatus();
    }

    /// <summary>定时器每拍：后台线程读一次 DNS 缓存，拿回 UI 线程做增量比对。</summary>
    private async void Timer_Tick(object? sender, EventArgs e)
    {
        if (_polling) return; // 上一拍还没回来就跳过，避免 WMI 查询堆积
        _polling = true;
        try
        {
            var snapshot = await Task.Run(DnsCache.EnumerateDomains);
            if (IsDisposed) return;
            ProcessSnapshot(snapshot);
        }
        finally
        {
            _polling = false;
        }
    }

    /// <summary>把一次缓存快照并进候选表：跳过已覆盖 / 已丢弃 / 已知的，只处理新出现的域名。</summary>
    private void ProcessSnapshot(HashSet<string> snapshot)
    {
        var changed = false;
        foreach (var domain in snapshot)
        {
            if (_candidates.ContainsKey(domain) || _dismissed.Contains(domain)) continue;
            if (EntryCoverage.IsCoveredBy(_whitelist, domain)) continue; // 已有条目（含通配）能罩住它，不用再列
            var isNew = _sniffing && !_baseline.Contains(domain);
            _candidates[domain] = new SniffItem
            {
                Domain = domain,
                IsNew = isNew,
                Suggested = WhitelistPlanner.SuggestEntriesForHost(domain),
            };
            changed = true;
        }
        if (changed) RebuildList();
        UpdateStatus();
    }

    /// <summary>按当前候选表重建列表：新增的排前面，组内按域名字母序；勾选状态存在 _checkedDomains 里，重建后自然恢复。</summary>
    private void RebuildList()
    {
        var ordered = _candidates.Values
            .OrderByDescending(c => c.IsNew)
            .ThenBy(c => c.Domain, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var item in ordered) _list.Items.Add(item);
        }
        finally
        {
            _list.EndUpdate();
        }
        UpdateAddButton();
    }

    private void UpdateStatus()
    {
        var newCount = _candidates.Values.Count(c => c.IsNew);
        if (_sniffing)
            _status.Text = $"嗅探中… 候选 {_candidates.Count} 个（新增 {newCount} 个）";
        else if (_everStarted)
            _status.Text = $"已停止 · 候选 {_candidates.Count} 个（新增 {newCount} 个）";
        else
            _status.Text = "未开始";
    }

    private void UpdateAddButton()
    {
        var count = _checkedDomains.Count;
        _addBtn.Text = $"添加勾选（{count}）";
        UiStyle.SetPrimaryEnabled(_addBtn, count > 0);
    }

    /// <summary>“勾选新增项”：把所有开始嗅探之后新出现的候选勾上。</summary>
    private void CheckAllNew()
    {
        var added = false;
        foreach (var item in _list.Items.OfType<SniffItem>())
        {
            if (item.IsNew && _checkedDomains.Add(item.Domain)) added = true;
        }
        if (!added) return;
        _list.Invalidate();
        UpdateAddButton();
    }

    /// <summary>
    /// “清空列表”：把当前显示的候选加入本次会话的忽略表（否则 500ms 后又会从 DNS 缓存里读回来），清空勾选；
    /// 嗅探保持运行，不清系统缓存——之后新解析出的域名照常出现（以前这里会顺手停止嗅探，用户清完列表就再也抓不到东西了）。
    /// </summary>
    private void ClearList()
    {
        foreach (var domain in _candidates.Keys) _dismissed.Add(domain);
        _candidates.Clear();
        _checkedDomains.Clear();
        _list.Items.Clear();
        UpdateAddButton();
        UpdateStatus();
    }

    /// <summary>切换某一行的勾选状态（点行、按空格都走这里）：改 _checkedDomains、重画该行、刷新按钮计数。</summary>
    private void ToggleAt(int index)
    {
        if (index < 0 || index >= _list.Items.Count) return;
        if (_list.Items[index] is not SniffItem item) return;
        if (!_checkedDomains.Remove(item.Domain)) _checkedDomains.Add(item.Domain);
        _list.Invalidate(_list.GetItemRectangle(index));
        UpdateAddButton();
    }

    /// <summary>左键点整行即切换勾选（不用精准点方框）；点在空白处 / 滚动条上不响应。</summary>
    private void List_MouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var index = _list.IndexFromPoint(e.Location);
        if (index < 0) return;
        ToggleAt(index);
    }

    /// <summary>键盘空格切换当前选中行的勾选，方便不用鼠标。</summary>
    private void List_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Space) return;
        ToggleAt(_list.SelectedIndex);
        e.Handled = true;
    }

    /// <summary>“添加勾选”：按列表顺序收集勾选域名的建议条目，交回主窗口。</summary>
    private void AcceptChecked()
    {
        SelectedEntries.Clear();
        for (var i = 0; i < _list.Items.Count; i++)
        {
            if (_list.Items[i] is SniffItem item && _checkedDomains.Contains(item.Domain))
            {
                SelectedEntries.AddRange(item.Suggested);
            }
        }
        if (SelectedEntries.Count == 0) return;
        _timer.Stop();
        DialogResult = DialogResult.OK;
        Close();
    }

    // =====================================================================
    // 列表自绘（黑金主题：黑底、方角复选框、金底黑勾；ListBox 的“选中态”不画高亮，勾选只看 _checkedDomains）
    // =====================================================================

    private void List_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count) return;
        if (_list.Items[e.Index] is not SniffItem item) return;

        var g = e.Graphics;
        using (var bg = new SolidBrush(UiStyle.Bg))
        {
            g.FillRectangle(bg, e.Bounds);
        }

        // 方框（方角，拒绝圆角）
        var box = LogicalToDeviceUnits(14);
        var boxRect = new Rectangle(e.Bounds.Left + 8, e.Bounds.Top + (e.Bounds.Height - box) / 2, box, box);
        var isChecked = _checkedDomains.Contains(item.Domain);
        if (isChecked)
        {
            // 勾选：金底
            using var fill = new SolidBrush(UiStyle.Accent);
            g.FillRectangle(fill, boxRect);
        }
        using (var pen = new Pen(isChecked ? UiStyle.Accent : UiStyle.ButtonBorder))
        {
            g.DrawRectangle(pen, boxRect.X, boxRect.Y, boxRect.Width - 1, boxRect.Height - 1);
        }
        if (isChecked)
        {
            // 勾选：黑勾
            var oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(UiStyle.OnAccent, Math.Max(1.5f, box / 8f))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            float x = boxRect.X, y = boxRect.Y, w = boxRect.Width, h = boxRect.Height;
            g.DrawLines(pen, new[]
            {
                new PointF(x + w * 0.22f, y + h * 0.52f),
                new PointF(x + w * 0.43f, y + h * 0.72f),
                new PointF(x + w * 0.80f, y + h * 0.28f),
            });
            g.SmoothingMode = oldMode;
        }

        // 行内各段：域名（新增项加粗）→ 来源标签 → 建议条目
        var xPos = (float)(boxRect.Right + LogicalToDeviceUnits(8));
        xPos = DrawInline(g, item.Domain, item.IsNew ? _boldFont : Font, UiStyle.Text, xPos, e.Bounds);

        xPos += LogicalToDeviceUnits(10);
        var tagColor = item.IsNew ? UiStyle.Accent : UiStyle.Muted;
        xPos = DrawInline(g, item.IsNew ? "新增" : "已有缓存", Font, tagColor, xPos, e.Bounds);

        xPos += LogicalToDeviceUnits(14);
        DrawInline(g, "→ " + item.SuggestionText, Font, UiStyle.Muted, xPos, e.Bounds);
    }

    /// <summary>在行内画一段文字（垂直居中），返回下一段的起始 x。</summary>
    private static float DrawInline(Graphics g, string text, Font font, Color color, float x, Rectangle bounds)
    {
        var size = TextRenderer.MeasureText(g, text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        var rect = new Rectangle((int)x, bounds.Top, size.Width + 2, bounds.Height);
        TextRenderer.DrawText(g, text, font, rect, color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        return x + size.Width;
    }
}
