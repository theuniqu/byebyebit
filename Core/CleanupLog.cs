using System.Text;
using ByeByeBit.Models;

namespace ByeByeBit.Core;

public enum LogStatus
{
    Info,
    Deleted,
    Simulated,
    ProtectedSaves,
    ProtectedSystem,
    Skipped,
    Error,
}

public sealed record LogEntry(DateTime Time, LogStatus Status, string Kind, string Target, long Size, long Freed, string Reason);

/// <summary>Структурированный журнал прохода: сканирование, тест, удаление. Сохраняется в .txt.</summary>
public sealed class CleanupLog
{
    private readonly object _sync = new();
    private readonly List<LogEntry> _entries = new();

    public CleanupLog(InstalledApp app, bool dryRun)
    {
        AppName = app.Name;
        Publisher = app.PublisherText;
        Version = app.VersionText;
        InstallLocation = app.LocationText;
        Source = app.Source;
        DryRun = dryRun;
        Started = DateTime.Now;
        Info($"Начало прохода. Режим: {ModeText}.");
    }

    public string AppName { get; }
    public string Publisher { get; }
    public string Version { get; }
    public string InstallLocation { get; }
    public string Source { get; }
    public bool DryRun { get; }
    public DateTime Started { get; }
    public DateTime? Finished { get; private set; }
    public string? SavedPath { get; set; }

    public string ModeText => DryRun ? "DRY RUN (тестовый прогон — ничего не удалено)" : "REAL DELETE (реальное удаление)";

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_sync) return _entries.ToList();
        }
    }

    public long FreedBytes
    {
        get
        {
            lock (_sync) return _entries.Sum(e => e.Freed);
        }
    }

    public void Add(LogStatus status, string kind, string target, long size = 0, string reason = "", long? freed = null)
    {
        long f = freed ?? (status is LogStatus.Deleted or LogStatus.Simulated ? size : 0);
        lock (_sync) _entries.Add(new LogEntry(DateTime.Now, status, kind, target, size, f, reason));
    }

    public void Info(string text) => Add(LogStatus.Info, "ИНФО", text);

    public void Finish()
    {
        if (Finished != null) return;
        Info("Проход завершён.");
        Finished = DateTime.Now;
    }

    public static string StatusText(LogStatus status) => status switch
    {
        LogStatus.Deleted => "УДАЛЕНО",
        LogStatus.Simulated => "СИМУЛЯЦИЯ УДАЛЕНИЯ",
        LogStatus.ProtectedSaves => "ЗАЩИЩЕНО (СОХРАНЕНИЯ)",
        LogStatus.ProtectedSystem => "ЗАЩИЩЕНО (СИСТЕМА)",
        LogStatus.Skipped => "ПРОПУЩЕНО",
        LogStatus.Error => "ОШИБКА",
        _ => "ИНФО",
    };

    public int Count(LogStatus status)
    {
        lock (_sync) return _entries.Count(e => e.Status == status);
    }

    public string DefaultFileName =>
        $"ByeByeBit_Report_{Fmt.SafeFileName(AppName)}_{Started:yyyy-MM-dd_HH-mm-ss}.txt";

    public string ToText()
    {
        var entries = Entries;
        var sb = new StringBuilder();
        var line = new string('=', 78);
        var thin = new string('-', 78);

        sb.AppendLine(line);
        sb.AppendLine("  ByeByeBit — отчёт очистки");
        sb.AppendLine(line);
        sb.AppendLine($"Начало            : {Started:dd.MM.yyyy HH:mm:ss}");
        sb.AppendLine($"Окончание         : {(Finished.HasValue ? Finished.Value.ToString("dd.MM.yyyy HH:mm:ss") : "проход не завершён")}");
        sb.AppendLine($"Приложение        : {AppName}");
        sb.AppendLine($"Издатель          : {Publisher}");
        sb.AppendLine($"Версия            : {Version}");
        sb.AppendLine($"Папка установки   : {InstallLocation}");
        sb.AppendLine($"Источник записи   : {Source}");
        sb.AppendLine($"Режим             : {ModeText}");
        sb.AppendLine($"Компьютер         : {Environment.MachineName}, пользователь {Environment.UserName}");
        sb.AppendLine(thin);
        sb.AppendLine("ИТОГ");
        foreach (var status in new[] { LogStatus.Deleted, LogStatus.Simulated, LogStatus.ProtectedSaves, LogStatus.ProtectedSystem, LogStatus.Skipped, LogStatus.Error })
            sb.AppendLine($"  {StatusText(status),-24} : {entries.Count(e => e.Status == status)}");
        long freed = entries.Sum(e => e.Freed);
        sb.AppendLine(DryRun
            ? $"  Было бы освобождено      : {Fmt.Size(freed)} ({freed:N0} байт)"
            : $"  Освобождено места        : {Fmt.Size(freed)} ({freed:N0} байт)");
        long kept = entries.Where(e => e.Status == LogStatus.ProtectedSaves).Sum(e => e.Size);
        if (kept > 0) sb.AppendLine($"  Сохранения не тронуты    : {Fmt.Size(kept)}");
        sb.AppendLine(thin);
        sb.AppendLine("ЖУРНАЛ");
        sb.AppendLine("Формат: [время] [СТАТУС] тип | путь или ключ | размер / освобождено — причина");
        sb.AppendLine();

        foreach (var e in entries)
        {
            sb.Append('[').Append(e.Time.ToString("HH:mm:ss")).Append("] [").Append(StatusText(e.Status)).Append("] ");
            if (e.Status == LogStatus.Info)
            {
                sb.AppendLine(e.Target);
                continue;
            }
            sb.Append(e.Kind).Append(" | ").Append(e.Target);
            if (e.Size > 0 || e.Freed > 0)
            {
                sb.Append(" | ").Append(Fmt.Size(e.Size));
                if (e.Freed > 0 && e.Freed != e.Size) sb.Append(" / освобождено ").Append(Fmt.Size(e.Freed));
            }
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(e.Reason))
                sb.Append("           причина: ").AppendLine(e.Reason.Replace("\r", "").Replace("\n", "\n           "));
        }

        sb.AppendLine(line);
        sb.AppendLine(DryRun
            ? "Тестовый прогон: файлы, папки и ключи реестра НЕ изменялись."
            : "Резервные копии удалённых ключей реестра: " + Path.Combine(AppSettings.DataDir, "RegistryBackups"));
        sb.AppendLine(line);
        return sb.ToString();
    }

    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, ToText(), new UTF8Encoding(true));
        SavedPath = path;
    }
}
