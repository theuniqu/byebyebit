using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ByeByeBit.Core;

/// <summary>Процесс, удерживающий файл (по данным Restart Manager).</summary>
public sealed class LockingProcess
{
    public int Pid { get; init; }
    public string Name { get; init; } = "";
    public string AppName { get; init; } = "";
    public string AppType { get; init; } = "";
    public string ServiceName { get; init; } = "";
    public string? ExePath { get; init; }
    public bool Restartable { get; init; }
    public bool IsCritical { get; init; }

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(Name).Append(" — PID ").Append(Pid).Append(" — ").Append(AppType);
        if (!string.IsNullOrEmpty(AppName) && !AppName.Equals(Name, StringComparison.OrdinalIgnoreCase))
            sb.Append(" («").Append(AppName).Append("»)");
        if (!string.IsNullOrEmpty(ServiceName)) sb.Append(", служба ").Append(ServiceName);
        if (IsCritical) sb.Append(" [системный или сам ByeByeBit — завершать не буду]");
        return sb.ToString();
    }
}

/// <summary>
/// Обёртка над Windows Restart Manager API (rstrtmgr.dll): кто держит файл.
/// Сессия всегда закрывается в finally.
/// </summary>
public static class RestartManager
{
    private const int CCH_RM_SESSION_KEY = 32;
    private const int CCH_RM_MAX_APP_NAME = 255;
    private const int CCH_RM_MAX_SVC_NAME = 63;
    private const int ERROR_SUCCESS = 0;
    private const int ERROR_MORE_DATA = 234;

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    private enum RM_APP_TYPE
    {
        RmUnknownApp = 0,
        RmMainWindow = 1,
        RmOtherWindow = 2,
        RmService = 3,
        RmExplorer = 4,
        RmConsole = 5,
        RmCritical = 1000,
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCH_RM_MAX_APP_NAME + 1)]
        public string strAppName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCH_RM_MAX_SVC_NAME + 1)]
        public string strServiceShortName;

        public RM_APP_TYPE ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;

        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, StringBuilder strSessionKey);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(
        uint pSessionHandle,
        uint nFiles,
        string[] rgsFilenames,
        uint nApplications,
        [In] RM_UNIQUE_PROCESS[]? rgApplications,
        uint nServices,
        string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(
        uint dwSessionHandle,
        out uint pnProcInfoNeeded,
        ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[]? rgAffectedApps,
        ref uint lpdwRebootReasons);

    /// <summary>Процессы, которые держат хотя бы один из файлов. Папки Restart Manager не поддерживает — передавайте файлы.</summary>
    public static List<LockingProcess> GetLockingProcesses(IReadOnlyCollection<string> files)
    {
        var result = new List<LockingProcess>();
        var list = files.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (list.Length == 0) return result;

        var key = new StringBuilder(CCH_RM_SESSION_KEY + 1);
        int rc = RmStartSession(out uint session, 0, key);
        if (rc != ERROR_SUCCESS) throw new Win32Exception(rc, "RmStartSession: не удалось открыть сессию Restart Manager");

        try
        {
            // регистрируем порциями — при тысячах файлов один вызов может не пройти
            const int chunk = 256;
            for (int i = 0; i < list.Length; i += chunk)
            {
                var part = list.Skip(i).Take(chunk).ToArray();
                rc = RmRegisterResources(session, (uint)part.Length, part, 0, null, 0, null);
                if (rc != ERROR_SUCCESS) throw new Win32Exception(rc, "RmRegisterResources: не удалось зарегистрировать файлы");
            }

            RM_PROCESS_INFO[]? infos = null;
            uint count = 0;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                uint reasons = 0;
                rc = RmGetList(session, out uint needed, ref count, infos, ref reasons);
                if (rc == ERROR_SUCCESS) break;
                if (rc != ERROR_MORE_DATA) throw new Win32Exception(rc, "RmGetList: не удалось получить список процессов");
                count = needed;
                infos = new RM_PROCESS_INFO[needed];
            }
            if (rc != ERROR_SUCCESS) throw new Win32Exception(rc, "RmGetList: список процессов меняется слишком быстро");

            for (int i = 0; i < count && infos != null; i++)
            {
                var info = infos[i];
                int pid = info.Process.dwProcessId;
                string name = info.strAppName ?? "";
                try
                {
                    using var p = Process.GetProcessById(pid);
                    name = p.ProcessName;
                }
                catch
                {
                    // процесс уже завершился — оставляем имя из Restart Manager
                }

                var exePath = Native.GetProcessPath(pid);
                bool systemBinary = exePath != null && SafetyGuard.IsSystemPath(exePath);
                result.Add(new LockingProcess
                {
                    Pid = pid,
                    Name = name,
                    AppName = info.strAppName ?? "",
                    AppType = TypeText(info.ApplicationType),
                    ServiceName = info.strServiceShortName ?? "",
                    ExePath = exePath,
                    Restartable = info.bRestartable,
                    IsCritical = pid == Environment.ProcessId || pid <= 4 || SafetyGuard.IsCriticalProcess(name) ||
                                 (info.ApplicationType == RM_APP_TYPE.RmCritical && systemBinary),
                });
            }
        }
        finally
        {
            RmEndSession(session);
        }

        return result.GroupBy(r => r.Pid).Select(g => g.First()).ToList();
    }

    [DllImport("rstrtmgr.dll")]
    private static extern int RmShutdown(uint dwSessionHandle, uint lActionFlags, IntPtr fnStatus);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmRestart(uint dwSessionHandle, int dwRestartFlags, IntPtr fnStatus);

    private const uint RmForceShutdown = 0x1;

    /// <summary>
    /// Штатно закрывает процессы, держащие файлы (в т. ч. Проводник), выполняет работу и запускает их снова.
    /// Возвращает текст ошибки или null.
    /// </summary>
    public static string? RunWithLockersRestarted(IReadOnlyCollection<string> files, Action work)
    {
        var list = files.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (list.Length == 0)
        {
            work();
            return null;
        }
        var key = new StringBuilder(CCH_RM_SESSION_KEY + 1);
        int rc = RmStartSession(out uint session, 0, key);
        if (rc != ERROR_SUCCESS) return "RmStartSession: код " + rc;
        string? error = null;
        try
        {
            const int chunk = 256;
            for (int i = 0; i < list.Length; i += chunk)
            {
                var part = list.Skip(i).Take(chunk).ToArray();
                rc = RmRegisterResources(session, (uint)part.Length, part, 0, null, 0, null);
                if (rc != ERROR_SUCCESS) return "RmRegisterResources: код " + rc;
            }
            rc = RmShutdown(session, RmForceShutdown, IntPtr.Zero);
            if (rc != ERROR_SUCCESS) error = "RmShutdown: код " + rc;
            Thread.Sleep(600);
            work();
            rc = RmRestart(session, 0, IntPtr.Zero);
            if (rc != ERROR_SUCCESS) error = (error == null ? "" : error + "; ") + "RmRestart: код " + rc;
        }
        finally
        {
            RmEndSession(session);
        }
        return error;
    }

    private static string TypeText(RM_APP_TYPE type) => type switch
    {
        RM_APP_TYPE.RmMainWindow => "приложение с окном",
        RM_APP_TYPE.RmOtherWindow => "приложение (фоновое окно)",
        RM_APP_TYPE.RmService => "служба Windows",
        RM_APP_TYPE.RmExplorer => "Проводник",
        RM_APP_TYPE.RmConsole => "консольное приложение",
        RM_APP_TYPE.RmCritical => "процесс, который нельзя закрыть штатно",
        _ => "неизвестный тип",
    };
}
