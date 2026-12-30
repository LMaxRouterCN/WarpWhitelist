using System.Drawing;
using System.Windows.Forms;

namespace WarpWhitelist;

/// <summary>
/// 统一的黑金配色与按钮工厂：黑灰白做中性色、金做主色，绿 / 橙 / 红做语义色；方角
/// （FlatStyle.Flat 不走系统圆角按钮）。界面里所有颜色都从这里的字段取，改主题只改这一处。
/// </summary>
internal static class UiStyle
{
    // ---- 黑 / 灰 / 白：中性色 ----
    public static readonly Color Bg = Color.FromArgb(0x12, 0x12, 0x12);          // 窗口底色（黑）
    public static readonly Color Surface = Color.FromArgb(0x1C, 0x1C, 0x1C);     // 面板 / 列表 / 对话框底色（深黑）
    public static readonly Color SurfaceAlt = Color.FromArgb(0x26, 0x26, 0x26);  // 次级面：列头、输入框（灰黑）
    public static readonly Color Border = Color.FromArgb(0x3A, 0x3A, 0x3A);      // 描边 / 分隔线（灰）
    public static readonly Color Text = Color.FromArgb(0xF2, 0xF2, 0xF2);        // 主文字（白）
    public static readonly Color Muted = Color.FromArgb(0x9C, 0x9C, 0x9C);       // 次要文字（灰）

    // ---- 金：主色（主按钮、选中行、强调文字） ----
    public static readonly Color Accent = Color.FromArgb(0xD4, 0xAF, 0x37);
    public static readonly Color AccentHover = Color.FromArgb(0xE2, 0xC2, 0x55);
    public static readonly Color AccentPressed = Color.FromArgb(0xB1, 0x8F, 0x2B);
    public static readonly Color OnAccent = Color.FromArgb(0x14, 0x14, 0x14);    // 金底上的文字（黑）

    // ---- 语义色：绿 = 成功 / 白名单，橙 = 警告 / 黑名单，红 = 错误 ----
    public static readonly Color Success = Color.FromArgb(0x4C, 0xAF, 0x50);
    public static readonly Color Warning = Color.FromArgb(0xFF, 0x98, 0x00);
    public static readonly Color Danger = Color.FromArgb(0xF4, 0x43, 0x36);

    // ---- 黑名单模式提示条：黄底黑字 ----
    public static readonly Color BannerBg = Color.FromArgb(0xFF, 0xD5, 0x4F);

    // ---- 次按钮的灰阶与禁用态 ----
    public static readonly Color ButtonBg = Color.FromArgb(0x26, 0x26, 0x26);
    public static readonly Color ButtonBorder = Color.FromArgb(0x4A, 0x4A, 0x4A);
    public static readonly Color HoverGray = Color.FromArgb(0x30, 0x30, 0x30);
    public static readonly Color DisabledPrimary = Color.FromArgb(0x3B, 0x35, 0x24); // 暗金灰：主按钮禁用时的底色

    /// <summary>界面统一字体（中文用微软雅黑 UI）。</summary>
    public static Font BaseFont() => new("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

    /// <summary>
    /// 生成一个方角按钮：primary=true 为金底黑字（主操作），否则为灰黑底浅字（次操作）。
    /// 高度统一 30，尺寸由调用方设置。
    /// </summary>
    public static Button CreateButton(string text, bool primary)
    {
        var b = new Button
        {
            Text = text,
            FlatStyle = FlatStyle.Flat,
            UseVisualStyleBackColor = false,
            Cursor = Cursors.Hand,
            BackColor = primary ? Accent : ButtonBg,
            ForeColor = primary ? OnAccent : Text,
            Height = 30,
        };
        // 主按钮不要边框；次按钮 1px 灰边。FlatStyle.Flat 让按钮保持直角，不被 Win11 画成圆角
        b.FlatAppearance.BorderSize = primary ? 0 : 1;
        b.FlatAppearance.BorderColor = ButtonBorder;
        b.FlatAppearance.MouseOverBackColor = primary ? AccentHover : HoverGray;
        b.FlatAppearance.MouseDownBackColor = primary ? AccentPressed : Border;
        return b;
    }

    /// <summary>
    /// 主按钮在启用 / 禁用之间切换：Flat 按钮禁用时底色和文字色不会自动变灰，这里手动换成暗金灰底 + 灰字。
    /// </summary>
    public static void SetPrimaryEnabled(Button b, bool enabled)
    {
        b.Enabled = enabled;
        b.BackColor = enabled ? Accent : DisabledPrimary;
        b.ForeColor = enabled ? OnAccent : Muted;
    }

    /// <summary>
    /// 生成一个深色右键菜单（方角、黑灰底、白字、悬停灰底）：系统默认的浅色 ContextMenuStrip 跟黑金界面不搭。
    /// 没有图标，所以设置 ShowImageMargin=false 去掉左侧留白。
    /// </summary>
    public static ContextMenuStrip CreateContextMenu()
    {
        return new ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            BackColor = SurfaceAlt,
            ForeColor = Text,
            ShowImageMargin = false,
            Font = BaseFont(),
        };
    }
}

/// <summary>深色右键菜单的调色板：把 ToolStripProfessionalRenderer 用到的系统色全部换成黑金配色。</summary>
internal sealed class DarkColorTable : ProfessionalColorTable
{
    public override Color MenuBorder => UiStyle.Border;
    public override Color MenuItemBorder => UiStyle.Accent;
    public override Color ToolStripDropDownBackground => UiStyle.SurfaceAlt;
    public override Color ImageMarginGradientBegin => UiStyle.SurfaceAlt;
    public override Color ImageMarginGradientMiddle => UiStyle.SurfaceAlt;
    public override Color ImageMarginGradientEnd => UiStyle.SurfaceAlt;
    public override Color MenuItemSelected => UiStyle.HoverGray;
    public override Color MenuItemSelectedGradientBegin => UiStyle.HoverGray;
    public override Color MenuItemSelectedGradientEnd => UiStyle.HoverGray;
    public override Color MenuItemPressedGradientBegin => UiStyle.SurfaceAlt;
    public override Color MenuItemPressedGradientEnd => UiStyle.SurfaceAlt;
    public override Color SeparatorDark => UiStyle.Border;
    public override Color SeparatorLight => UiStyle.Border;
}

/// <summary>
/// 右键菜单渲染器：方角（不做系统圆角 / 渐变），深灰底，悬停项灰底，文字按可用 / 禁用换色。
/// </summary>
internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColorTable())
    {
        RoundedEdges = false; // 不要圆角
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var bg = new SolidBrush(UiStyle.SurfaceAlt);
        e.Graphics.FillRectangle(bg, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        // 方角 1px 灰边
        using var pen = new Pen(UiStyle.Border);
        var r = e.AffectedBounds;
        e.Graphics.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        // 只有启用项且被选中 / 悬停时才画底色（禁用项保持菜单底色）
        if (!e.Item.Enabled || !e.Item.Selected) return;
        using var bg = new SolidBrush(UiStyle.HoverGray);
        e.Graphics.FillRectangle(bg, new Rectangle(Point.Empty, e.Item.Size));
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? UiStyle.Text : UiStyle.Muted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(UiStyle.Border);
        var y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 6, y, e.Item.Width - 6, y);
    }
}
