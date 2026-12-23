using System.Diagnostics;

namespace ByeByeBit.Core;

public static class ProcessTools
{
    public sealed record RunningProcess(int Pid, string Name, string Path);

    /// <summary>Процессы, запущенные из папки (будут держать файлы при удалении).</summary>
    public static List<RunningProcess> RunningFrom(string dir)
    {
        var result = new List<RunningProcess>();
        var root = FsUtil.NormPath(dir);
        int self = Environment.ProcessId;
        foreach (var p in Native.SnapshotProcesses())
        {
            if (p.Pid == self || p.Pid <= 4) continue;
            var path = Native.GetProcessPath(p.Pid);
            if (path != null && SafetyGuard.IsUnder(FsUtil.NormPath(path), root))
                result.Add(new RunningProcess(p.Pid, System.IO.Path.GetFileNameWithoutExtension(path), path));
        }
        return result;
    }

    /// <summary>Завершает процесс (или останавливает службу). Системные и Проводник не трогает.</summary>
    public static bool TryKill(int pid, string name, string? serviceName, out string error)
    {
        error = "";
        if (pid == Environment.ProcessId)
        {
            error = "это сам ByeByeBit";
            return false;
        }
        if (pid <= 4 || SafetyGuard.IsCriticalProcess(name))
        {
            error = "критичный системный процесс — не завершаю";
            return false;
        }
        if (name.Equals("explorer", StringComparison.OrdinalIgnoreCase))
        {
            error = "Проводник не завершаю — закрой его окна с этой папкой и нажми «Повторить»";
            return false;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(serviceName))
            {
                if (SafetyGuard.IsCriticalService(serviceName))
                {
                    error = "критичная служба Windows — не останавливаю";
                    return false;
                }
                Sys.Run("sc.exe", $"stop \"{serviceName}\"", 30000);
                Thread.Sleep(1500);
            }

            using var p = Process.GetProcessById(pid);
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(5000);
            }
            return true;
        }
        catch (ArgumentException)
        {
            return true; // процесса уже нет
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
