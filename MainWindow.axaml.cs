using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ByeByeBit.Core;
using ByeByeBit.Models;

namespace ByeByeBit;

public partial class MainWindow : Window
{
    private readonly List<InstalledApp> _all = new();
    private readonly ObservableCollection<InstalledApp> _visible = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly DispatcherTimer _searchTimer;
    private readonly bool _isAdmin = Sys.IsAdmin();

    private CancellationTokenSource? _cancelCts;
    private CancellationTokenSource? _sizeCts;
    private CancellationTokenSource? _iconCts;
    private int _kindFilter;
    private string _sortField = "New";
    private bool _sortAsc = true;
    private CleanupLog? _lastLog;
    private bool _busy;
    private bool _ready;

    private UpdateInfo? _pendingUpdate;
    private bool _updating;

    private double _shownTotal;
    private double _shownGames;
    private double _shownSize;

    public MainWindow()
    {
        InitializeComponent();
        AppsList.ItemsSource = _visible;

        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            ApplyView();
        };

        DryRunSwitch.IsChecked = _settings.DryRun;
        AutoSaveSwitch.IsChecked = _settings.AutoSaveReport;
        AutoUpdateSwitch.IsChecked = _settings.AutoUpdate;
        VersionText.Text = "ByeByeBit v" + Updater.CurrentVersionText;
        ApplyDryRunUi();
        UpdateDisk();
        _ready = true;
        KnownApps.Initialize();

        Opened += async (_, _) =>
        {
            // карточки появляются по очереди, снизу вверх
            int delay = 0;
            foreach (var card in this.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("card")))
            {
                Animate.Appear(card, 420, 16, delay);
                delay += 70;
            }
            await LoadAppsAsync();
            await CheckUpdatesAsync(manual: false);
        };
    }

    // ═══════════════════════ список ═══════════════════════

    private async Task LoadAppsAsync(string? finalStatus = null)
    {
        _sizeCts?.Cancel();
        _iconCts?.Cancel();
        SetBusy(true, "Прогреваю сканер...");
        try
        {
            var progress = new Progress<string>(s => StatusText.Text = s);
            var scanned = await AppScanner.ScanAsync(progress, CancellationToken.None, false);
            // мусор (среды выполнения, SDK, драйверы, служебные компоненты) в список не попадает
            var list = await Task.Run(() => scanned.Where(a => !AppNoise.IsNoise(a)).ToList());
            int freshCount = await Task.Run(() => KnownApps.Apply(list));
            var selectedName = (AppsList.SelectedItem as InstalledApp)?.Name;
            _all.Clear();
            _all.AddRange(list);
            foreach (var a in list)
                a.PropertyChanged += (_, ev) =>
                {
                    if (ev.PropertyName == nameof(InstalledApp.IsMarked)) UpdateBatchBar();
                };
            _bulkMarking = true;
            SelectAllBox.IsChecked = false;
            _bulkMarking = false;
            UpdateBatchBar();
            ApplyView();
            if (selectedName != null) AppsList.SelectedItem = _visible.FirstOrDefault(a => a.Name == selectedName);

            var news = freshCount > 0 ? $" Новых с прошлого раза: {freshCount} — подсвечены." : "";
            var ready = _isAdmin
                ? $"Готов. Нашёл {list.Count} программ, игр и лаунчеров.{news} Выбирай, кого провожаем."
                : $"Нашёл {list.Count} программ, но запущен БЕЗ прав администратора — часть хвостов будет недоступна.{news}";
            SetBusy(false, finalStatus ?? ready);

            _iconCts = new CancellationTokenSource();
            _ = IconLoader.LoadAsync(list, _iconCts.Token);
            _ = FillSizesAsync(list);
        }
        catch (Exception ex)
        {
            SetBusy(false, "Сканер споткнулся: " + ex.Message);
        }
    }

    private async Task FillSizesAsync(List<InstalledApp> apps)
    {
        _sizeCts = new CancellationTokenSource();
        var ct = _sizeCts.Token;
        var todo = apps.Where(a => a.SizeBytes == 0 && a.InstallLocation.Length > 3).ToList();
        int done = 0;
        foreach (var app in todo)
        {
            if (ct.IsCancellationRequested) return;
            done++;
            CountText.Text = $"Считаю, кто сколько места отожрал... {done}/{todo.Count}";
            var location = app.InstallLocation;
            bool store = app.IsStoreApp;
            long size = await Task.Run(() =>
                Directory.Exists(location) && (store || SafetyGuard.Check(location, out _) != GuardVerdict.Blocked)
                    ? FsUtil.DirSize(location, ct)
                    : 0);
            if (ct.IsCancellationRequested) return;
            if (size > 0) app.SizeBytes = size;
        }
        UpdateStats();
        TrimMemory();
    }

    /// <summary>После тяжёлых обходов диска отдаём ненужную память системе.</summary>
    private static void TrimMemory()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
    }

    private bool Matches(InstalledApp app)
    {
        var q =SearchBox.Text?.Trim() ?? "";
        if (q.Length == 0) return true;
        return app.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
               app.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
               app.InstallLocation.Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    private void ApplyView()
    {
        IEnumerable<InstalledApp> q = _all.Where(Matches);
        q = _sortField switch
        {
            "SizeBytes" => q.OrderByDescending(a => a.SizeBytes),
            "Name" => q.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase),
            // \u00AB\u041D\u043E\u0432\u044B\u0435\u00BB: \u0441\u043D\u0430\u0447\u0430\u043B\u0430 \u043F\u043E\u044F\u0432\u0438\u0432\u0448\u0438\u0435\u0441\u044F \u0441 \u043F\u0440\u043E\u0448\u043B\u043E\u0433\u043E \u0437\u0430\u0445\u043E\u0434\u0430, \u0434\u0430\u043B\u044C\u0448\u0435 \u2014 \u0441\u0432\u0435\u0436\u0438\u0435 \u0443\u0441\u0442\u0430\u043D\u043E\u0432\u043A\u0438 \u0441\u0432\u0435\u0440\u0445\u0443
            _ => q.OrderByDescending(a => a.IsNew)
                  .ThenByDescending(a => a.InstallDate ?? DateTime.MinValue)
                  .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        var selected = AppsList.SelectedItem;
        _visible.Clear();
        foreach (var app in q) _visible.Add(app);
        if (selected is InstalledApp s && _visible.Contains(s)) AppsList.SelectedItem = s;
        EmptyHint.IsVisible = _visible.Count == 0 && _all.Count > 0;
        UpdateStats();
    }

    private void UpdateStats()
    {
        long total = _all.Sum(a => a.SizeBytes);
        var shown = _visible.Count == _all.Count ? $"{_all.Count} приложений" : $"{_visible.Count} из {_all.Count}";
        CountText.Text = $"{shown} · {Fmt.Size(total)}" + (_diskText.Length > 0 ? " · " + _diskText : "");

        double max = Math.Max(1, _all.Count > 0 ? _all.Max(a => a.SizeBytes) : 1);
        foreach (var app in _all)
        {
            app.SizeRatio = Math.Clamp(Math.Sqrt(app.SizeBytes / max), 0, 1);
            app.SharePercent = total > 0 ? app.SizeBytes * 100.0 / total : 0;
        }
    }

    private string _diskText = "";

    private void UpdateDisk()
    {
        try
        {
            var parts = new List<string>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    parts.Add($"{d.Name.TrimEnd('\\')} {Fmt.Size(d.AvailableFreeSpace)}");
                }
                catch { }
            }
            _diskText = parts.Count > 0 ? "свободно: " + string.Join(" · ", parts) : "";
        }
        catch
        {
            _diskText = "";
        }
    }

    private void UpdateShareArc()
    {
    }

    private void Search_Changed(object? sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void Sort_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { IsChecked: true } rb) return;
        _sortField = (string)rb.Tag!;
        ApplyView();
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        UpdateDisk();
        await LoadAppsAsync();
    }

    private void Apps_SelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateDetails();

    private void UpdateDetails()
    {
        var app = AppsList.SelectedItem as InstalledApp;
        bool changed = !ReferenceEquals(DetailsPanel.DataContext, app);
        DetailsPanel.DataContext = app;
        if (changed && app != null) Animate.Appear(DetailsPanel, 300, 12);
        DetailsPanel.IsVisible = app != null;
        NoSelectionHint.IsVisible = app == null;
        if (app != null)
        {
            OpenFolderButton.IsEnabled = !_busy && app.InstallLocation.Length > 3 && Directory.Exists(app.InstallLocation);
            UpdateShareArc();
        }
    }

    private void OpenFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (AppsList.SelectedItem is InstalledApp app && Directory.Exists(app.InstallLocation))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{app.InstallLocation}\"") { UseShellExecute = true });
    }

    // ═══════════════════════ режимы и отчёт ═══════════════════════

    private void DryRun_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _settings.DryRun = DryRunSwitch.IsChecked == true;
        _settings.Save();
        ApplyDryRunUi();
        UpdateBatchBar();
    }

    private void AutoSave_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _settings.AutoSaveReport = AutoSaveSwitch.IsChecked == true;
        _settings.Save();
    }

    private void AutoUpdate_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _settings.AutoUpdate = AutoUpdateSwitch.IsChecked == true;
        _settings.Save();
    }

    private void ApplyDryRunUi()
    {
        bool dry = DryRunSwitch.IsChecked == true;
        DryHint.IsVisible = false; // режим и так виден: плашка вверху и текст кнопки
        NukeText.Text = dry ? "Прогнать тест →" : "Снести под чистую →";
        ModePill.IsVisible = dry; // плашка видна только в тестовом прогоне
    }

    private async void SaveReport_Click(object? sender, RoutedEventArgs e)
    {
        if (_lastLog == null) return;
        var dir = _settings.EffectiveReportsDir;
        try { Directory.CreateDirectory(dir); } catch { }
        var start = await StorageProvider.TryGetFolderFromPathAsync(dir);
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Сохранить отчёт ByeByeBit",
            SuggestedFileName = _lastLog.DefaultFileName,
            DefaultExtension = "txt",
            SuggestedStartLocation = start,
            FileTypeChoices = new[] { new FilePickerFileType("Текстовый отчёт") { Patterns = new[] { "*.txt" } } },
        });
        var path = file?.TryGetLocalPath();
        if (path == null) return;
        try
        {
            _lastLog.Save(path);
            StatusText.Text = "Отчёт сохранён: " + path;
        }
        catch (Exception ex)
        {
            await DarkDialog.Ask(this, "Не получилось сохранить отчёт", ex.Message, null, new[] { "Ясно" });
        }
    }

    private async void Junk_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var window = new JunkWindow(DryRunSwitch.IsChecked == true);
        await window.ShowDialog(this);
        UpdateDisk();
        if (window.FreedTotal > 0)
        {
            StatusText.Text = $"Системный мусор вычищен: освобождено {Fmt.Size(window.FreedTotal)}.";
            TrimMemory();
        }
    }

    private void OpenReports_Click(object? sender, RoutedEventArgs e)
    {
        var dir = _settings.EffectiveReportsDir;
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не открыл папку отчётов: " + ex.Message;
        }
    }

    private void AutoSaveIfNeeded(CleanupLog log)
    {
        if (AutoSaveSwitch.IsChecked != true) return;
        try
        {
            var path = Path.Combine(_settings.EffectiveReportsDir, log.DefaultFileName);
            log.Save(path);
            StatusText.Text += "  ·  отчёт: " + path;
        }
        catch (Exception ex)
        {
            StatusText.Text += "  ·  отчёт не сохранился: " + ex.Message;
        }
    }

    // ═══════════════════════ занятость ═══════════════════════

    private void SetBusy(bool busy, string status, CancellationTokenSource? cancel = null)
    {
        _busy = busy;
        _cancelCts = busy ? cancel : null;
        StatusText.Text = status;
        BusyBar.IsVisible = busy;
        CancelButton.IsVisible = busy && cancel != null;
        StatusDot.Fill = (IBrush)this.FindResource(busy ? "AmberFg" : "GreenPillFg")!;
        SearchBox.IsEnabled = !busy;
        SortChips.IsEnabled = !busy;
        AppsList.IsEnabled = !busy;
        NukeButton.IsEnabled = !busy;
        DryRunSwitch.IsEnabled = !busy;
        RefreshButton.IsEnabled = !busy;
        SaveReportButton.IsEnabled = !busy && _lastLog != null;
        UpdateDetails();
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        _cancelCts?.Cancel();
        CancelButton.IsVisible = false;
    }

    // ═══════════════════════ обновления ═══════════════════════

    private async Task CheckUpdatesAsync(bool manual)
    {
        if (_updating) return;
        if (manual) CheckUpdatesText.Text = "Проверяю...";
        var info = await Updater.CheckAsync();
        if (manual) CheckUpdatesText.Text = "Обновления";

        if (info == null)
        {
            if (manual) StatusText.Text = $"У тебя последняя версия — v{Updater.CurrentVersionText}.";
            return;
        }

        _pendingUpdate = info;
        var notes = info.Notes.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().TrimStart('-', '*', '•', ' ')).FirstOrDefault(l => l.Length > 0) ?? "Исправления и улучшения";
        UpdateTitle.Text = $"Вышла версия {info.Version.ToString(3)} — у тебя {Updater.CurrentVersionText}";
        UpdateNotes.Text = notes;
        ToolTip.SetTip(UpdateNotes, info.Notes);
        UpdateProgress.IsVisible = false;
        UpdateButton.IsEnabled = true;
        UpdateButtonText.Text = "Обновить";
        UpdateBanner.IsVisible = true;
        Animate.Appear(UpdateBanner, 420, -24);

        if (!manual && _settings.AutoUpdate && !_busy && Updater.IsInstalledCopy)
            await InstallUpdateAsync(info);
    }

    private async Task InstallUpdateAsync(UpdateInfo info)
    {
        if (_updating) return;
        if (_busy)
        {
            await DarkDialog.Ask(this, "Сначала доделаю текущее",
                "Сейчас идёт сканирование или удаление. Обновлюсь, когда закончу — нажми «Обновить» ещё раз.", null, new[] { "Ок" });
            return;
        }
        _updating = true;
        UpdateButton.IsEnabled = false;
        UpdateButtonText.Text = "Качаю...";
        UpdateTitle.Text = $"Обновляюсь до {info.Version.ToString(3)}...";
        UpdateProgress.IsVisible = true;
        UpdateProgress.Value = 0;
        try
        {
            var progress = new Progress<double>(p =>
            {
                UpdateProgress.Value = p;
                UpdateNotes.Text = $"Скачано {p:P0} из {Fmt.Size(info.Size)}";
            });
            await Updater.DownloadAndRunAsync(info, progress);
            UpdateTitle.Text = "Ставлю новую версию — ByeByeBit перезапустится сам";
            UpdateNotes.Text = "";
            await Task.Delay(800);
            Close();
        }
        catch (Exception ex)
        {
            _updating = false;
            UpdateTitle.Text = "Не получилось обновиться";
            UpdateNotes.Text = ex.Message;
            UpdateProgress.IsVisible = false;
            UpdateButton.IsEnabled = true;
            UpdateButtonText.Text = "Ещё раз";
        }
    }

    private async void Update_Click(object? sender, RoutedEventArgs e)
    {
        if (_pendingUpdate != null) await InstallUpdateAsync(_pendingUpdate);
    }

    private void UpdateClose_Click(object? sender, RoutedEventArgs e)
    {
        if (!_updating) UpdateBanner.IsVisible = false;
    }

    private async void CheckUpdates_Click(object? sender, RoutedEventArgs e) => await CheckUpdatesAsync(manual: true);

    // ═══════════════════════ главный сценарий ═══════════════════════

    private async void Nuke_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || AppsList.SelectedItem is not InstalledApp app) return;
        await StartCleanupAsync(new List<InstalledApp> { app });
    }

    private async void BatchNuke_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var marked = _all.Where(a => a.IsMarked).ToList();
        if (marked.Count == 0) return;
        await StartCleanupAsync(marked);
    }

    // ═══════════════════════ отметки и панель выбора ═══════════════════════

    private bool _bulkMarking;

    private void SelectAll_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_ready || _bulkMarking) return;
        _bulkMarking = true;
        bool mark = SelectAllBox.IsChecked == true;
        foreach (var app in _visible) app.IsMarked = mark;
        _bulkMarking = false;
        UpdateBatchBar();
    }

    private void ClearMarks_Click(object? sender, RoutedEventArgs e)
    {
        _bulkMarking = true;
        foreach (var app in _all) app.IsMarked = false;
        SelectAllBox.IsChecked = false;
        _bulkMarking = false;
        UpdateBatchBar();
    }

    private void UpdateBatchBar()
    {
        if (_bulkMarking) return;
        var marked = _all.Where(a => a.IsMarked).ToList();
        bool show = marked.Count > 0;
        if (show)
        {
            BatchTitle.Text = $"Выбрано {marked.Count} · ~{Fmt.Size(marked.Sum(a => a.SizeBytes))}";
            BatchSub.Text = string.Join(", ", marked.Take(6).Select(a => a.Name)) + (marked.Count > 6 ? $" и ещё {marked.Count - 6}" : "");
            bool dry = DryRunSwitch.IsChecked == true;
            BatchNukeText.Text = dry ? $"Прогнать тест ({marked.Count}) →" : $"Снести выбранные ({marked.Count}) →";
        }
        if (show == BatchBar.IsVisible && (!show || BatchBar.Opacity > 0.5)) return;
        if (show)
        {
            BatchBar.IsVisible = true;
            Animate.Slide((TranslateTransform)BatchBar.RenderTransform!, 30, 0, 260);
            BatchBar.Opacity = 1;
        }
        else
        {
            BatchBar.Opacity = 0;
            Animate.Slide((TranslateTransform)BatchBar.RenderTransform!, 0, 30, 200, () => { if (!_all.Any(a => a.IsMarked)) BatchBar.IsVisible = false; });
        }
    }

    private async Task StartCleanupAsync(List<InstalledApp> apps)
    {
        bool dry = DryRunSwitch.IsChecked == true;
        var subject = apps.Count == 1
            ? apps[0]
            : new InstalledApp
            {
                Name = $"{apps.Count} программ: " + Fmt.Shorten(string.Join(", ", apps.Select(a => a.Name)), 140),
                Source = "Пакетное удаление",
            };
        var log = new CleanupLog(subject, dry);
        _lastLog = log;
        _sizeCts?.Cancel();
        try
        {
            await RunCleanupAsync(apps, dry, log);
        }
        catch (OperationCanceledException)
        {
            log.Info("Операция остановлена пользователем.");
            SetBusy(false, "Остановил. Ничего лишнего не трогал.");
        }
        catch (Exception ex)
        {
            log.Add(LogStatus.Error, "Сбой", "внутренняя ошибка ByeByeBit", 0, ex.ToString());
            SetBusy(false, "Что-то пошло не так: " + ex.Message);
        }
        finally
        {
            log.Finish();
            AutoSaveIfNeeded(log);
            SaveReportButton.IsEnabled = !_busy;
        }
    }

    private async Task RunCleanupAsync(List<InstalledApp> apps, bool dry, CleanupLog log)
    {
        SetBusy(true, "Собираю приметы: имя, издатель, папка, exe-файлы...");
        var contexts = await Task.Run(() => apps.Select(CleanupContext.Build).ToList());
        foreach (var ctx in contexts)
        {
            var who = apps.Count > 1 ? $"[{ctx.App.Name}] " : "";
            log.Info(who + "Папка установки: " + (ctx.InstallDir ?? "не найдена"));
            log.Info(who + "Ключевые слова поиска: " + (ctx.Matcher.Keys.Count > 0 ? string.Join(", ", ctx.Matcher.Keys) : "—"));
            if (ctx.Matcher.PublisherKeys.Count > 0)
                log.Info(who + "Издатель (для вложенных папок и ключей): " + string.Join(", ", ctx.Matcher.PublisherKeys));
            if (ctx.ExeNames.Count > 0) log.Info(who + "Исполняемые файлы: " + string.Join(", ", ctx.ExeNames.Take(40)));
            if (ctx.SteamAppId != null) log.Info(who + "Steam AppID: " + ctx.SteamAppId);
        }

        // 1. штатные деинсталляторы
        if (apps.Count == 1)
        {
            if (!await StepUninstallerAsync(apps[0], UninstallRunner.Parse(apps[0].UninstallString), dry, log)) return;
        }
        else if (!await StepUninstallersBatchAsync(apps, dry, log)) return;

        // 2. хвосты — по всем программам, общий список без повторов
        using var scanCts = new CancellationTokenSource();
        var items = new List<LeftoverItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int blocked = 0;
        for (int i = 0; i < contexts.Count; i++)
        {
            var ctx = contexts[i];
            var prefix = contexts.Count > 1 ? $"({i + 1}/{contexts.Count}) {ctx.App.Name}: " : "";
            SetBusy(true, prefix + "Ищу спрятанные хвосты и кэш...", scanCts);
            var progress = new Progress<string>(s => StatusText.Text = prefix + s);
            var scan = await Task.Run(() => new LeftoverScanner(ctx).Scan(progress, scanCts.Token), scanCts.Token);
            foreach (var (path, reason) in scan.Blocked) log.Add(LogStatus.ProtectedSystem, "Защита системы", path, 0, reason);
            blocked += scan.Blocked.Count;
            foreach (var item in scan.Items)
                if (seen.Add(item.Key)) items.Add(item);
        }

        log.Info($"Найдено объектов: {items.Count}, из них защищённых сохранений: {items.Count(i => i.IsProtected)}, " +
                 $"заблокировано защитой системы: {blocked}.");

        if (items.Count == 0)
        {
            log.Info("Остатков не найдено.");
            SetBusy(false, "Хвостов не нашёл — тут и так чисто. Ни одного лишнего бита.");
            ClearMarksAfterRun(apps);
            return;
        }

        // 3. общий предпросмотр
        SetBusy(true, "Жду твоего решения в предпросмотре...");
        var subject = apps.Count == 1 ? $"«{apps[0].Name}»" : $"{apps.Count} программ";
        var preview = new PreviewWindow(subject, items, dry);
        if (!await preview.ShowAsync(this))
        {
            log.Info("Предпросмотр закрыт без удаления — ничего не тронуто.");
            SetBusy(false, "Отбой. Ничего не трогал.");
            return;
        }

        foreach (var ctx in contexts)
            if (!await StepRunningProcessesAsync(ctx, dry, log)) return;
        foreach (var item in items.Where(i => !i.IsChecked))
            log.Add(item.IsProtected ? LogStatus.ProtectedSaves : LogStatus.Skipped, item.KindText, item.Display, item.SizeBytes,
                item.IsProtected ? item.Note + " — по умолчанию не удаляется" : "галочка снята пользователем");

        var chosen = items.Where(i => i.IsChecked).ToList();
        var engine = new CleanupEngine(items);

        if (dry)
        {
            foreach (var item in chosen)
            {
                if (!engine.CheckGuard(item, out var reason))
                    log.Add(LogStatus.ProtectedSystem, item.KindText, item.Display, item.SizeBytes, reason);
                else
                    log.Add(LogStatus.Simulated, item.KindText, item.Display, item.SizeBytes,
                        item.IsProtected ? "сохранение включено вручную после предупреждения" : item.Note);
            }
            SetBusy(false, $"Тестовый прогон окончен: снёс бы {log.Count(LogStatus.Simulated)} объектов, ~{Fmt.Size(log.FreedBytes)}. Ничего не тронуто.");
            return;
        }

        SetBusy(true, "Сношу под чистую...");
        var deleteProgress = new Progress<string>(s => StatusText.Text = s);
        var outcomes = await Task.Run(() => chosen.Select(i => engine.Execute(i, deleteProgress)).ToList());
        outcomes = await ResolveFailuresAsync(engine, outcomes, log, deleteProgress);
        WriteOutcomes(outcomes, log);

        int ok = outcomes.Count(o => o.Success);
        int bad = outcomes.Count - ok;
        var final = bad == 0
            ? $"Ни одного лишнего бита не уцелело. Снесено {ok}, освобождено {Fmt.Size(log.FreedBytes)}."
            : $"Почти чисто: снесено {ok}, не поддались {bad} — подробности в отчёте. Освобождено {Fmt.Size(log.FreedBytes)}.";
        UpdateDisk();
        await LoadAppsAsync(final);
    }

    private async Task<bool> StepUninstallerAsync(InstalledApp app, UninstallCommand? cmd, bool dry, CleanupLog log)
    {
        if (app.IsStoreApp)
        {
            int s = await DarkDialog.Ask(this, dry ? $"Тестовый прогон: «{app.Name}»" : $"Снести «{app.Name}»?",
                dry
                    ? "Это приложение Microsoft Store. В тестовом прогоне пакет не удаляю — только поищу хвосты и запишу в отчёт."
                    : "Это приложение Microsoft Store. Шаг 1 — Windows удалит пакет. Шаг 2 — поищу хвосты. Шаг 3 — предпросмотр с галочками.",
                "Пакет: " + app.PackageFullName, new[] { dry ? "Поехали (тест)" : "Удалить пакет", "Отмена" }, 0, danger: !dry);
            if (s != 0)
            {
                log.Info("Отменено пользователем до начала.");
                SetBusy(false, "Отбой. Ничего не трогал.");
                return false;
            }
            if (dry)
            {
                log.Add(LogStatus.Simulated, "Пакет Store", app.PackageFullName!, 0, "в тестовом прогоне пакет не удаляется");
                return true;
            }
            SetBusy(true, "Windows удаляет пакет приложения...");
            var error = await StoreApps.RemoveAsync(app.PackageFullName!);
            if (error == null) log.Add(LogStatus.Deleted, "Пакет Store", app.PackageFullName!, app.SizeBytes, "удалён через менеджер пакетов Windows");
            else
            {
                log.Add(LogStatus.Error, "Пакет Store", app.PackageFullName!, 0, error);
                await DarkDialog.Ask(this, "Windows не удалила пакет", error + "\n\nПродолжаю: поищу и покажу хвосты.", null, new[] { "Дальше" });
            }
            return true;
        }

        if (cmd == null)
        {
            int c = await DarkDialog.Ask(this, $"У «{app.Name}» нет штатного деинсталлятора",
                "Ничего страшного: найду её папку и все хвосты сам и покажу полный список с галочками перед удалением." +
                (dry ? "\n\nВключён тестовый прогон — ничего не удалю." : ""),
                null, new[] { dry ? "Поехали (тест)" : "Искать хвосты", "Отмена" }, 0, danger: !dry);
            if (c != 0)
            {
                log.Info("Отменено пользователем до начала поиска.");
                SetBusy(false, "Отбой. Ничего не трогал.");
                return false;
            }
            log.Info("Штатного деинсталлятора нет (UninstallString пуст).");
            return true;
        }

        if (dry)
        {
            int c = await DarkDialog.Ask(this, $"Тестовый прогон: «{app.Name}»",
                "Включён Dry Run: деинсталлятор НЕ запускаю и ничего не удаляю. Сразу поищу хвосты и запишу в отчёт, что снёс бы.\n\n" +
                "Учти: программа пока установлена, поэтому её основная папка тоже попадёт в список — в реальном режиме её убрал бы штатный деинсталлятор.",
                "Команда деинсталлятора:\n" + cmd.Display, new[] { "Поехали (тест)", "Отмена" });
            if (c != 0)
            {
                log.Info("Отменено пользователем до начала поиска.");
                SetBusy(false, "Отбой. Ничего не трогал.");
                return false;
            }
            log.Add(LogStatus.Simulated, "Деинсталлятор", cmd.Display, 0, "в тестовом прогоне штатный деинсталлятор не запускается");
            return true;
        }

        int choice = await DarkDialog.Ask(this, $"Снести «{app.Name}»?",
            "Шаг 1 — штатный деинсталлятор: так правильнее, он сам уберёт свои службы, драйверы и записи.\n" +
            "Шаг 2 — глубокий поиск хвостов: AppData, ProgramData, кэш шейдеров, ярлыки, реестр, службы, задачи.\n" +
            "Шаг 3 — предпросмотр с галочками. Без твоего «да» ничего не удалю, сохранения игр по умолчанию в исключениях.",
            "Команда: " + cmd.Display, new[] { "Запустить деинсталлятор", "Без него — сразу искать хвосты", "Отмена" }, 0, danger: true);
        if (choice is < 0 or 2)
        {
            log.Info("Отменено пользователем до запуска деинсталлятора.");
            SetBusy(false, "Отбой. Ничего не трогал.");
            return false;
        }
        if (choice == 1)
        {
            log.Add(LogStatus.Skipped, "Деинсталлятор", cmd.Display, 0, "пользователь выбрал удаление без штатного деинсталлятора");
            return true;
        }

        using var waitCts = new CancellationTokenSource();
        SetBusy(true, "Жду, пока штатный деинсталлятор доделает своё...", waitCts);
        log.Info("Запускаю штатный деинсталлятор: " + cmd.Display);
        try
        {
            var result = await UninstallRunner.RunAsync(cmd, waitCts.Token);
            if (result.Handoff)
            {
                SetBusy(true, "Удаление передано лаунчеру — жду, пока ты там закончишь...");
                await DarkDialog.Ask(this, "Удаление передано лаунчеру",
                    $"«{app.Name}» удаляется через свой лаунчер. Подтверди удаление в его окне и, когда он закончит, нажми «Готово» — я поищу хвосты.",
                    null, new[] { "Готово" });
                log.Info("Удаление передано лаунчеру/протоколу: " + cmd.Display);
            }
            else
            {
                bool okCode = result.ExitCode is 0 or 3010 or 1641;
                log.Info($"Деинсталлятор завершился, код выхода {result.ExitCode}" + (okCode ? "." : " — возможно, удаление отменено или прошло с ошибкой."));
            }
        }
        catch (OperationCanceledException)
        {
            log.Info("Перестал ждать деинсталлятор по команде пользователя — перехожу к поиску хвостов.");
        }
        catch (Exception ex)
        {
            log.Add(LogStatus.Error, "Деинсталлятор", cmd.Display, 0, ex.Message);
            await DarkDialog.Ask(this, "Деинсталлятор не запустился", ex.Message + "\n\nНичего, продолжаю: найду и покажу всё, что осталось.",
                null, new[] { "Дальше" });
        }
        return true;
    }

    private void ClearMarksAfterRun(List<InstalledApp> apps)
    {
        foreach (var a in apps) a.IsMarked = false;
        UpdateBatchBar();
    }

    /// <summary>Пакет: одно подтверждение, затем штатные деинсталляторы по очереди.</summary>
    private async Task<bool> StepUninstallersBatchAsync(List<InstalledApp> apps, bool dry, CleanupLog log)
    {
        var list = string.Join("\n", apps.Select(a => "• " + a.Name + " — " +
            (a.IsStoreApp ? "пакет Microsoft Store" : a.HasUninstaller ? "штатный деинсталлятор" : "нет деинсталлятора, удалю файлы сам")));

        if (dry)
        {
            int c = await DarkDialog.Ask(this, $"Тестовый прогон: {apps.Count} программ",
                "Включён Dry Run: деинсталляторы НЕ запускаю и ничего не удаляю. Поищу хвосты сразу у всех и запишу в один отчёт, что снёс бы.",
                list, new[] { "Поехали (тест)", "Отмена" });
            if (c != 0)
            {
                log.Info("Отменено пользователем до начала.");
                SetBusy(false, "Отбой. Ничего не трогал.");
                return false;
            }
            foreach (var a in apps)
                log.Add(LogStatus.Simulated, a.IsStoreApp ? "Пакет Store" : "Деинсталлятор",
                    a.IsStoreApp ? a.PackageFullName! : (a.HasUninstaller ? a.UninstallString : a.Name), 0,
                    "в тестовом прогоне деинсталлятор не запускается");
            return true;
        }

        int choice = await DarkDialog.Ask(this, $"Снести {apps.Count} программ?",
            "Шаг 1 — штатные деинсталляторы по очереди: в каждом окне подтверди удаление.\n" +
            "Шаг 2 — поиск хвостов сразу у всех: AppData, ProgramData, кэш, ярлыки, реестр, службы, задачи.\n" +
            "Шаг 3 — один общий предпросмотр с галочками. Без твоего «да» ничего не удалю, сохранения игр защищены.",
            list, new[] { "Запускать деинсталляторы по очереди", "Без них — сразу искать хвосты", "Отмена" }, 0, danger: true);
        if (choice is < 0 or 2)
        {
            log.Info("Отменено пользователем до запуска деинсталляторов.");
            SetBusy(false, "Отбой. Ничего не трогал.");
            return false;
        }
        if (choice == 1)
        {
            foreach (var a in apps) log.Add(LogStatus.Skipped, "Деинсталлятор", a.Name, 0, "пользователь выбрал удаление без штатного деинсталлятора");
            return true;
        }

        for (int i = 0; i < apps.Count; i++)
        {
            var app = apps[i];
            var step = $"({i + 1}/{apps.Count}) {app.Name}";
            if (app.IsStoreApp)
            {
                SetBusy(true, step + ": Windows удаляет пакет...");
                var error = await StoreApps.RemoveAsync(app.PackageFullName!);
                if (error == null) log.Add(LogStatus.Deleted, "Пакет Store", app.PackageFullName!, app.SizeBytes, "удалён через менеджер пакетов Windows");
                else log.Add(LogStatus.Error, "Пакет Store", app.PackageFullName!, 0, error);
                continue;
            }

            var cmd = UninstallRunner.Parse(app.UninstallString);
            if (cmd == null)
            {
                log.Info($"{app.Name}: штатного деинсталлятора нет — файлы удалю сам.");
                continue;
            }

            using var waitCts = new CancellationTokenSource();
            SetBusy(true, step + ": жду, пока деинсталлятор доделает своё...", waitCts);
            log.Info($"{app.Name}: запускаю штатный деинсталлятор: {cmd.Display}");
            try
            {
                var result = await UninstallRunner.RunAsync(cmd, waitCts.Token);
                if (result.Handoff)
                {
                    await DarkDialog.Ask(this, $"«{app.Name}»: удаление передано лаунчеру",
                        "Подтверди удаление в окне лаунчера и, когда он закончит, нажми «Готово» — перейду к следующей программе.",
                        null, new[] { "Готово" });
                    log.Info($"{app.Name}: удаление передано лаунчеру: {cmd.Display}");
                }
                else
                {
                    log.Info($"{app.Name}: деинсталлятор завершился, код выхода {result.ExitCode}.");
                }
            }
            catch (OperationCanceledException)
            {
                log.Info($"{app.Name}: перестал ждать деинсталлятор по команде пользователя.");
            }
            catch (Exception ex)
            {
                log.Add(LogStatus.Error, "Деинсталлятор", cmd.Display, 0, $"{app.Name}: {ex.Message}");
            }
        }
        return true;
    }

    private async Task<bool> StepRunningProcessesAsync(CleanupContext ctx, bool dry, CleanupLog log)
    {
        if (ctx.InstallDir == null || !Directory.Exists(ctx.InstallDir)) return true;
        var dir = ctx.InstallDir;
        var running = await Task.Run(() => ProcessTools.RunningFrom(dir));
        if (running.Count == 0) return true;

        var list = string.Join("\n", running.Select(r => $"{r.Name} (PID {r.Pid}) — {r.Path}"));
        if (dry)
        {
            log.Info("В реальном режиме помешали бы запущенные процессы:\n" + list);
            return true;
        }

        int c = await DarkDialog.Ask(this, "Программа ещё работает",
            "Эти процессы запущены из папки программы и будут держать файлы. Завершить их перед удалением?",
            list, new[] { "Завершить и продолжить", "Продолжить как есть", "Отмена" }, 0, danger: true);
        if (c is < 0 or 2)
        {
            log.Info("Отменено пользователем: программа ещё работает.");
            SetBusy(false, "Отбой. Ничего не трогал.");
            return false;
        }
        if (c == 0)
        {
            foreach (var r in running)
            {
                if (ProcessTools.TryKill(r.Pid, r.Name, null, out var error))
                    log.Info($"Завершён процесс {r.Name} (PID {r.Pid}) перед удалением.");
                else
                    log.Add(LogStatus.Error, "Процесс", $"{r.Name} (PID {r.Pid})", 0, "не удалось завершить: " + error);
            }
            await Task.Delay(800);
        }
        return true;
    }

    private async Task<List<ItemOutcome>> ResolveFailuresAsync(CleanupEngine engine, List<ItemOutcome> outcomes, CleanupLog log,
        IProgress<string> progress)
    {
        for (int round = 0; round < 3; round++)
        {
            var failed = outcomes.Where(o => !o.Success && !o.Blocked && o.FailedPaths.Count > 0).ToList();
            if (failed.Count == 0) break;

            StatusText.Text = "Кто-то держит файлы — спрашиваю у Restart Manager, кто именно...";
            string? rmError = null;
            await Task.Run(() =>
            {
                foreach (var o in failed)
                {
                    var files = o.FailedPaths.Where(File.Exists).Take(800).ToList();
                    if (files.Count == 0) continue;
                    try { o.Lockers = RestartManager.GetLockingProcesses(files); }
                    catch (Exception ex) { rmError = ex.Message; }
                }
            });

            var lockers = failed.SelectMany(o => o.Lockers).GroupBy(l => l.Pid).Select(g => g.First()).ToList();
            var details = new StringBuilder();
            if (lockers.Count > 0)
            {
                details.AppendLine("Блокирующие процессы (Restart Manager):");
                foreach (var l in lockers) details.Append("  • ").AppendLine(l.ToString());
                details.AppendLine();
            }
            else
            {
                details.AppendLine(rmError != null
                    ? "Restart Manager не смог определить процессы: " + rmError
                    : "Restart Manager не нашёл держащих процессов: возможно, нет прав доступа, папка открыта в Проводнике/терминале или её держит драйвер (античит).");
                details.AppendLine();
            }
            details.AppendLine($"Не удалось удалить ({failed.Sum(o => o.FailedPaths.Count)}):");
            foreach (var o in failed)
            foreach (var p in o.FailedPaths.Take(15))
                details.Append("  • ").AppendLine(p);
            details.Append("Причина: ").AppendLine(failed.First().Error);

            bool canKill = lockers.Any(l => !l.IsCritical);
            bool explorer = lockers.Any(l => l.Name.Equals("explorer", StringComparison.OrdinalIgnoreCase));
            var buttons = explorer
                ? new[] { "Перезапустить Проводник и повторить", "Удалить при перезагрузке", "Пропустить" }
                : canKill
                    ? new[] { "Завершить процессы и повторить", "Удалить при перезагрузке", "Пропустить" }
                    : new[] { "Повторить", "Удалить при перезагрузке", "Пропустить" };
            int c = await DarkDialog.Ask(this, "Часть файлов занята", "Некоторые файлы или папки сейчас используются. Что делаем?",
                details.ToString(), buttons, 0, danger: canKill);

            if (c == 0)
            {
                foreach (var l in lockers.Where(l => !l.IsCritical && !l.Name.Equals("explorer", StringComparison.OrdinalIgnoreCase)))
                {
                    if (ProcessTools.TryKill(l.Pid, l.Name, l.ServiceName, out var error))
                        log.Info($"Завершён процесс {l.Name} (PID {l.Pid}, {l.AppType}) — держал файлы.");
                    else
                        log.Add(LogStatus.Error, "Процесс", $"{l.Name} (PID {l.Pid})", 0, "не удалось завершить: " + error);
                }
                await Task.Delay(700);
                StatusText.Text = explorer ? "Перезапускаю Проводник и пробую ещё раз..." : "Пробую ещё раз...";
                List<ItemOutcome> retried = new();
                if (explorer)
                {
                    var lockedFiles = failed.SelectMany(o => o.FailedPaths).Where(File.Exists).ToList();
                    var rmErr = await Task.Run(() => RestartManager.RunWithLockersRestarted(lockedFiles,
                        () => retried = failed.Select(o => engine.Execute(o.Item, progress)).ToList()));
                    log.Info(rmErr == null
                        ? "Проводник штатно перезапущен — он держал файлы (расширение контекстного меню)."
                        : "Перезапуск Проводника: " + rmErr);
                }
                else
                {
                    retried = await Task.Run(() => failed.Select(o => engine.Execute(o.Item, progress)).ToList());
                }
                foreach (var r in retried)
                {
                    int index = outcomes.FindIndex(x => ReferenceEquals(x.Item, r.Item));
                    r.Freed += outcomes[index].Freed;
                    if (!r.Success) r.Lockers = outcomes[index].Lockers;
                    outcomes[index] = r;
                }
                continue;
            }
            if (c == 1)
            {
                foreach (var o in failed) engine.ScheduleOnReboot(o);
                break;
            }
            foreach (var o in failed) o.SkippedByUser = true;
            break;
        }
        return outcomes;
    }

    private static void WriteOutcomes(List<ItemOutcome> outcomes, CleanupLog log)
    {
        foreach (var o in outcomes)
        {
            var item = o.Item;
            string lockersText = o.Lockers.Count > 0
                ? "; держит: " + string.Join(", ", o.Lockers.Select(l => $"{l.Name} (PID {l.Pid}, {l.AppType})"))
                : "";
            string firstFail = o.FailedPaths.Count > 0
                ? $"; не удалось: {o.FailedPaths[0]}" + (o.FailedPaths.Count > 1 ? $" и ещё {o.FailedPaths.Count - 1}" : "")
                : "";
            long size = item.IsFileSystem ? item.SizeBytes : 0;

            if (o.Blocked)
                log.Add(LogStatus.ProtectedSystem, item.KindText, item.Display, size, o.Error ?? "защита системы");
            else if (o.Success)
                log.Add(LogStatus.Deleted, item.KindText, item.Display, size,
                    (item.IsProtected ? "сохранение удалено по явному подтверждению; " : "") + (o.Note ?? item.Note), freed: o.Freed);
            else if (o.ScheduledOnReboot)
                log.Add(LogStatus.Skipped, item.KindText, item.Display, size, "занято — " + o.Note + lockersText, freed: o.Freed);
            else if (o.SkippedByUser)
                log.Add(LogStatus.Skipped, item.KindText, item.Display, size,
                    "занято, пропущено пользователем: " + o.Error + lockersText + firstFail, freed: o.Freed);
            else
                log.Add(LogStatus.Error, item.KindText, item.Display, size, (o.Error ?? "неизвестная ошибка") + lockersText + firstFail, freed: o.Freed);
        }
    }
}
