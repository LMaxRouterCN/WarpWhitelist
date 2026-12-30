using System.Drawing;
using System.Windows.Forms;

namespace WarpWhitelist;

/// <summary>统一的配色与按钮工厂：浅色、方角（FlatStyle.Flat 不走系统圆角按钮）。</summary>
internal static class UiStyle
{
    public static readonly Color Bg = Color.FromArgb(0xF3, 0xF3, 0xF3);
    public static readonly Color Surface = Color.White;
    public static readonly Color Border = Color.FromArgb(0xD9, 0xD9, 0xD9);
    public static readonly Color Text = Color.FromArgb(0x1B, 0x1B, 0x1B);
    public static readonly Color Muted = Color.FromArgb(0x60, 0x60, 0x60);
    public static readonly Color Accent = Color.FromArgb(0x00, 0x5F, 0xB8);
    public static readonly Color AccentHover = Color.FromArgb(0x1A, 0x74, 0xD1);
    public static readonly Color AccentPressed = Color.FromArgb(0x00, 0x4C, 0x94);
    public static readonly Color Success = Color.FromArgb(0x10, 0x7C, 0x10);
    public static readonly Color Warning = Color.FromArgb(0x9D, 0x5D, 0x00);
    public static readonly Color Danger = Color.FromArgb(0xC4, 0x2B, 0x1C);
    public static readonly Color BannerBg = Color.FromArgb(0xFF, 0xF4, 0xCE);
    public static readonly Color HoverGray = Color.FromArgb(0xEC, 0xEC, 0xEC);
    public static readonly Color DisabledPrimary = Color.FromArgb(0xC8, 0xC8, 0xC8);

    /// <summary>界面统一字体（中文用微软雅黑 UI）。</summary>
    public static Font BaseFont() => new("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

    /// <summary>
    /// 生成一个方角按钮：primary=true 为实心蓝底白字（主操作），否则为白底灰边（次操作）。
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
            BackColor = primary ? Accent : Surface,
            ForeColor = primary ? Color.White : Text,
            Height = 30,
        };
        // 主按钮不要边框；次按钮 1px 灰边。FlatStyle.Flat 让按钮保持直角，不被 Win11 画成圆角
        b.FlatAppearance.BorderSize = primary ? 0 : 1;
        b.FlatAppearance.BorderColor = Border;
        b.FlatAppearance.MouseOverBackColor = primary ? AccentHover : HoverGray;
        b.FlatAppearance.MouseDownBackColor = primary ? AccentPressed : Border;
        return b;
    }
}
