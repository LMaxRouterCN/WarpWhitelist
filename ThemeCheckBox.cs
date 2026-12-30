using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WarpWhitelist;

/// <summary>
/// 自绘的方角复选框：黑金主题下系统 CheckBox 的蓝白控件色不搭，这里整只自绘——
/// 方角方框 + 金色选中底 + 黑色对勾；支持禁用态与鼠标悬停高亮。
/// 交互（点击 / 空格切换、CheckedChanged 事件）仍由基类 CheckBox 负责，只接管绘制。
/// </summary>
public sealed class ThemeCheckBox : CheckBox
{
    private bool _hover;

    public ThemeCheckBox()
    {
        // 全自绘：不让系统主题画控件；保留基类的鼠标 / 键盘切换逻辑
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = UiStyle.Bg;
        ForeColor = UiStyle.Text;
        Font = UiStyle.BaseFont();
        Cursor = Cursors.Hand;
    }

    /// <summary>方框边长（按 DPI 换算后的像素）。</summary>
    private int BoxSize => LogicalToDeviceUnits(14);

    /// <summary>方框与文字之间的间距。</summary>
    private int BoxGap => LogicalToDeviceUnits(7);

    /// <summary>AutoSize 时按“方框 + 间距 + 文字宽度”算尺寸。</summary>
    public override Size GetPreferredSize(Size proposedSize)
    {
        var textSize = TextRenderer.MeasureText(Text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        var width = BoxSize + (Text.Length > 0 ? BoxGap + textSize.Width : 0) + 2;
        return new Size(width, Math.Max(BoxSize, textSize.Height) + 2);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        Invalidate();
        base.OnCheckedChanged(e);
    }

    protected override void OnTextChanged(EventArgs e)
    {
        Invalidate();
        base.OnTextChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var bg = new SolidBrush(BackColor))
        {
            g.FillRectangle(bg, ClientRectangle);
        }

        var box = BoxSize;
        var boxRect = new Rectangle(0, (Height - box) / 2, box, box);
        var enabled = Enabled;

        // 选中底：可用金色；禁用暗金灰
        if (Checked)
        {
            using var fill = new SolidBrush(enabled ? UiStyle.Accent : UiStyle.DisabledPrimary);
            g.FillRectangle(fill, boxRect);
        }

        // 方角描边：选中时金边，未选中时灰边（悬停变亮一点的灰 / 金色）
        var borderColor = !enabled ? UiStyle.Border : Checked ? UiStyle.Accent : _hover ? UiStyle.AccentHover : UiStyle.ButtonBorder;
        using (var pen = new Pen(borderColor))
        {
            g.DrawRectangle(pen, boxRect.X, boxRect.Y, boxRect.Width - 1, boxRect.Height - 1);
        }

        // 对勾：金底上用黑色（禁用态用灰）
        if (Checked)
        {
            var oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(enabled ? UiStyle.OnAccent : UiStyle.Muted, Math.Max(1.5f, box / 8f))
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

        // 文字：可用时用 ForeColor，禁用时灰
        if (Text.Length > 0)
        {
            var textColor = enabled ? ForeColor : UiStyle.Muted;
            var textRect = new Rectangle(boxRect.Right + BoxGap, 0, Width - boxRect.Right - BoxGap, Height);
            TextRenderer.DrawText(g, Text, Font, textRect, textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
