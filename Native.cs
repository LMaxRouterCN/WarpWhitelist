using System.Runtime.InteropServices;

namespace WarpWhitelist;

/// <summary>Win32 API 的小封装：关闭 Win11 给顶层窗口自动加的圆角、把标题栏切成深色。</summary>
internal static class Native
{
    // DwmSetWindowAttribute 的属性编号：窗口圆角偏好（Windows 11 22H2+）
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;

    // DWMWCP_DONOTROUND：不做圆角
    private const int DWMWCP_DONOTROUND = 1;

    // DwmSetWindowAttribute 的属性编号：深色标题栏（Windows 10 20H1+ 为 20，更老的 1903/1909 为 19）
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;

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

    /// <summary>把标题栏切成深色，跟黑金界面配套。旧系统没有这个属性时静默忽略。</summary>
    public static void UseDarkTitleBar(IntPtr hwnd)
    {
        try
        {
            var on = 1;
            // 先按 20H1+ 的属性号设；失败（返回非 0）再退回老属性号 19
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref on, sizeof(int));
            }
        }
        catch
        {
            // 系统不支持就保持默认，不影响功能
        }
    }
}
