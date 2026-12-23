using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ByeByeBit.Core;

public sealed class UninstallCommand
{
    public string FileName { get; init; } = "";
    public string Arguments { get; init; } = "";

    /// <summary>Удаление передаётся лаунчеру (steam://, протоколы) — дождаться процесса нельзя.</summary>
    public bool IsHandoff { get; init; }

    public string Display => string.IsNullOrEmpty(Arguments) ? FileName : FileName + " " + Arguments;
    public override string ToString() => Display;
}

public sealed class UninstallResult
{
    public int ExitCode { get; init; }
    public bool Handoff { get; init; }
}

/// <summary>Запуск штатного деинсталлятора и ожидание его самого и всех порождённых им процессов.</summary>
public static class UninstallRunner
{
    private static readonly Regex GuidRx = new(@"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}", RegexOptions.Compiled);
    private static readonly Regex UriRx = new(@"^[a-z][a-z0-9+.\-]*://", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MsiRx = new(@"^""?([^""]*\\)?msiexec(\.exe)?""?(\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static UninstallCommand? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = Environment.ExpandEnvironmentVariables(raw.Trim());

        if (UriRx.IsMatch(s)) return new UninstallCommand { FileName = s, IsHandoff = true };

        if (MsiRx.IsMatch(s))
        {
            var guid = GuidRx.Match(s);
            if (guid.Success) return new UninstallCommand { FileName = "msiexec.exe", Arguments = "/x " + guid.Value };
            var m = MsiRx.Match(s);
            return new UninstallCommand { FileName = "msiexec.exe", Arguments = s[m.Length..].Trim() };
        }

        string file, args;
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            if (end < 0)
            {
                file = s.Trim('"');
                args = "";
            }
            else
            {
                file = s[1..end];
                args = s[(end + 1)..].Trim();
            }
        }
        else
        {
            int exe = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe > 0)
            {
                file = s[..(exe + 4)];
                args = s[(exe + 4)..].Trim();
            }
            else
            {
                int space = s.IndexOf(' ');
                file = space > 0 ? s[..space] : s;
                args = space > 0 ? s[(space + 1)..].Trim() : "";
            }
        }

        bool handoff = args.Contains("://", StringComparison.Ordinal);
        return new UninstallCommand { FileName = file, Arguments = args, IsHandoff = handoff };
    }

    public static async Task<UninstallResult> RunAsync(UninstallCommand cmd, CancellationToken ct)
    {
        if (cmd.IsHandoff)
        {
            Process.Start(new ProcessStartInfo(cmd.FileName, cmd.Arguments) { UseShellExecute = true });
            return new UninstallResult { Handoff = true };
        }

        bool isMsi = cmd.FileName.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase);
        if (!isMsi && !File.Exists(cmd.FileName))
            throw new FileNotFoundException("Файл деинсталлятора не найден: " + cmd.FileName);

        var started = DateTime.Now;
        var psi = new ProcessStartInfo(cmd.FileName, cmd.Arguments)
        {
            UseShellExecute = true,
            WorkingDirectory = isMsi ? Environment.SystemDirectory : Path.GetDirectoryName(cmd.FileName) ?? "",
        };
        using var root = Process.Start(psi) ?? throw new InvalidOperationException("Деинсталлятор не запустился");

        // NSIS/Inno копируют себя во временную папку и сразу выходят — ждём всё «семейство» процессов
        var family = new HashSet<int> { root.Id };
        var startTimes = new Dictionary<int, bool>();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = Native.SnapshotProcesses();
            bool added;
            do
            {
                added = false;
                foreach (var p in snapshot)
                {
                    if (family.Contains(p.Pid) || !family.Contains(p.ParentPid)) continue;
                    if (!startTimes.TryGetValue(p.Pid, out var fresh))
                    {
                        fresh = StartedAfter(p.Pid, started);
                        startTimes[p.Pid] = fresh;
                    }
                    if (!fresh) continue;
                    family.Add(p.Pid);
                    added = true;
                }
            }
            while (added);

            bool rootAlive = !root.HasExited;
            bool childAlive = snapshot.Any(p => p.Pid != root.Id && family.Contains(p.Pid));
            if (!rootAlive && !childAlive) break;
            await Task.Delay(400, ct);
        }

        int code = 0;
        try { code = root.ExitCode; } catch { }
        return new UninstallResult { ExitCode = code };
    }

    private static bool StartedAfter(int pid, DateTime time)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.StartTime >= time.AddSeconds(-2);
        }
        catch
        {
            return true;
        }
    }
}
