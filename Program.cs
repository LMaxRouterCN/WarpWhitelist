using System.Text;

namespace WarpWhitelist;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // ApplicationConfiguration.Initialize 由 SDK 按 csproj 的设置生成（高 DPI、视觉风格等）
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
