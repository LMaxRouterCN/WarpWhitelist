using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WarpWhitelist.Core;

/// <summary>
/// 通过 Windows 服务控制管理器（advapi32）停止 / 启动 CloudflareWARP 服务。
/// 直接 P/Invoke，不依赖 System.ServiceProcess 的额外 NuGet 包。
/// 所有方法都是阻塞的，只允许在后台线程调用（界面线程不要直接调）。
/// </summary>
public static class WarpServiceController
{
    private const uint SC_MANAGER_CONNECT = 0x0001;
    // 服务访问权限位（注意不是服务类型常量）：QUERY_STATUS=0x4，START=0x10，STOP=0x20
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_STOP = 0x0020;

    private const uint SERVICE_CONTROL_STOP = 0x00000001;

    private const uint SERVICE_STOPPED = 1;
    private const uint SERVICE_RUNNING = 4;

    private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;
    private const int ERROR_SERVICE_NOT_ACTIVE = 1062;

    // SCM 的服务状态查询是同步 API，没有回调可用，只能短间隔轮询等待状态迁移。
    // 这是等待外部服务状态变化的必要轮询，且只在后台线程执行，不会卡住界面。
    private const int PollIntervalMs = 200;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenService(IntPtr scManager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr service, uint control, out SERVICE_STATUS status);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool StartService(IntPtr service, int argc, string[]? argv);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr service, out SERVICE_STATUS status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    /// <summary>停止 CloudflareWARP 服务并等待其进入 STOPPED 状态。</summary>
    public static void Stop(TimeSpan timeout)
    {
        var scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "打开服务控制管理器失败");
        try
        {
            var svc = OpenService(scm, SplitTunnelSettings.ServiceName, SERVICE_STOP | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "打开 CloudflareWARP 服务失败");
            try
            {
                if (!ControlService(svc, SERVICE_CONTROL_STOP, out _))
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err == ERROR_SERVICE_NOT_ACTIVE) return; // 服务本来就已经停了
                    throw new Win32Exception(err, "停止 CloudflareWARP 服务失败");
                }
                WaitForState(svc, SERVICE_STOPPED, timeout, "停止");
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    /// <summary>启动 CloudflareWARP 服务并等待其进入 RUNNING 状态。</summary>
    public static void Start(TimeSpan timeout)
    {
        var scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "打开服务控制管理器失败");
        try
        {
            var svc = OpenService(scm, SplitTunnelSettings.ServiceName, SERVICE_START | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "打开 CloudflareWARP 服务失败");
            try
            {
                if (!StartService(svc, 0, null))
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err != ERROR_SERVICE_ALREADY_RUNNING) throw new Win32Exception(err, "启动 CloudflareWARP 服务失败");
                }
                WaitForState(svc, SERVICE_RUNNING, timeout, "启动");
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    /// <summary>轮询服务状态直到到达目标状态，超时抛出 TimeoutException。</summary>
    private static void WaitForState(IntPtr service, uint targetState, TimeSpan timeout, string actionName)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (!QueryServiceStatus(service, out var status))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "查询 CloudflareWARP 服务状态失败");
            if (status.dwCurrentState == targetState) return;
            if (sw.Elapsed > timeout)
                throw new TimeoutException($"等待 CloudflareWARP 服务{actionName}超时（{timeout.TotalSeconds:0} 秒，当前状态码 {status.dwCurrentState}）");
            Thread.Sleep(PollIntervalMs);
        }
    }
}
