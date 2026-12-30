using System.Drawing;
using System.Windows.Forms;

namespace WarpWhitelist;

/// <summary>
/// 自绘的消息 / 确认对话框：方角、黑金风格的深色底（与主窗口同一套配色，不用系统 MessageBox）。
/// Confirm 有两个按钮（继续 / 取消），Info 只有一个（确定）。
/// </summary>
public sealed class UiDialog : Form
{
    private UiDialog(string title, string message, bool confirm)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = UiStyle.Surface;
        Font = UiStyle.BaseFont();
        AutoScaleMode = AutoScaleMode.Dpi;

        const int padding = 20;
        const int contentWidth = 420;
        const int buttonWidth = 88;
        const int buttonHeight = 30;

        // 用 TextRenderer 先量出换行后的高度，再决定对话框大小（避免 AutoSize 在句柄创建前的时序问题）
        var textSize = TextRenderer.MeasureText(message, Font, new Size(contentWidth, int.MaxValue), TextFormatFlags.WordBreak);
        var label = new Label
        {
            Text = message,
            AutoSize = false,
            Bounds = new Rectangle(padding, padding, contentWidth, textSize.Height + 4),
            ForeColor = UiStyle.Text,
        };
        Controls.Add(label);

        var buttonTop = label.Bottom + 18;

        var ok = UiStyle.CreateButton(confirm ? "继续" : "确定", primary: true);
        ok.SetBounds(padding + contentWidth - buttonWidth, buttonTop, buttonWidth, buttonHeight);
        ok.DialogResult = DialogResult.OK;
        Controls.Add(ok);
        AcceptButton = ok;

        if (confirm)
        {
            var cancel = UiStyle.CreateButton("取消", primary: false);
            cancel.SetBounds(ok.Left - 8 - buttonWidth, buttonTop, buttonWidth, buttonHeight);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);
            CancelButton = cancel;
        }

        ClientSize = new Size(padding * 2 + contentWidth, buttonTop + buttonHeight + padding);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Win11 会给对话框自动加圆角，这里明确关掉；标题栏切成深色
        Native.DisableRoundedCorners(Handle);
        Native.UseDarkTitleBar(Handle);
    }

    /// <summary>确认框：点“继续”返回 true；取消 / 关闭 / Esc 返回 false。</summary>
    public static bool Confirm(IWin32Window owner, string title, string message)
    {
        using var dialog = new UiDialog(title, message, confirm: true);
        return dialog.ShowDialog(owner) == DialogResult.OK;
    }

    /// <summary>提示框：只有一个“确定”按钮。</summary>
    public static void Info(IWin32Window owner, string title, string message)
    {
        using var dialog = new UiDialog(title, message, confirm: false);
        dialog.ShowDialog(owner);
    }
}
