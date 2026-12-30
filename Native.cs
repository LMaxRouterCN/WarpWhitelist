using System.Runtime.InteropServices;

namespace WarpWhitelist;

/// <summary>Win32 API 的小封装：关闭 Win11 给顶层窗口自动加的圆角。</summary>
internal static class Native
{
    // DwmSetWindowAttribute 的属性编号：窗口圆角偏好（Windows 11 22H2+）
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;

    // DWMWCP_DONOTROUND：不做圆角
    private const int DWMWCP_DONOTROUND = 1;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    /// <summary>告诉 DWM 不要给这个窗口加圆角。旧系统没有这个属性时静默忽略。</summary>
    public static void DisableRoundedCorners(IntPtr hwnd)
    {
        try
        {
            var preference = DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
        }
        catch
        {
            // 系统不支持就保持默认，不影响功能
        }
    }
}
