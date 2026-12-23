using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;
using ByeByeBit.Core;
using Microsoft.Win32;

namespace ByeByeBit.Models;

public enum AppKind
{
    Program,
    Game,
}

/// <summary>Установленная программа, игра или лаунчер.</summary>
public sealed class InstalledApp : INotifyPropertyChanged
{
    private AppKind _kind;
    private long _sizeBytes;
    private Bitmap? _icon;
    private double _sizeRatio;
    private double _sharePercent;

    public string Name { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    public DateTime? InstallDate { get; init; }
    public string InstallLocation { get; init; } = "";
    public string UninstallString { get; init; } = "";
    public string QuietUninstallString { get; init; } = "";
    public string DisplayIcon { get; init; } = "";
    public RegistryHive? RegHive { get; init; }
    public string RegSubKey { get; init; } = "";
    public string RegistryDisplay { get; init; } = "";
    public string Source { get; init; } = "";
    public string? SteamAppId { get; init; }
    public string? EpicManifest { get; set; }
    public bool SizeFromRegistry { get; init; }

    /// <summary>Приложение Microsoft Store (MSIX/AppX): удаляется через менеджер пакетов Windows.</summary>
    public string? PackageFullName { get; init; }
    public string? PackageFamilyName { get; init; }
    public bool IsStoreApp => PackageFullName != null;

    /// <summary>Запись, которую Windows прячет в «Установке и удалении программ» (SystemComponent=1).</summary>
    public bool IsSystemComponent { get; init; }

    /// <summary>Найдена только по папке: записи в реестре нет (например, осталась после переустановки Windows) —
    /// её не видят «Параметры» и другие деинсталляторы.</summary>
    public bool IsOrphan { get; init; }

    public AppKind Kind
    {
        get => _kind;
        set
        {
            _kind = value;
            OnChanged();
            OnChanged(nameof(KindText));
        }
    }

    public long SizeBytes
    {
        get => _sizeBytes;
        set
        {
            if (_sizeBytes == value) return;
            _sizeBytes = value;
            OnChanged();
            OnChanged(nameof(SizeText));
        }
    }

    public Bitmap? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            OnChanged();
            OnChanged(nameof(HasIcon));
            OnChanged(nameof(HasNoIcon));
        }
    }

    public bool HasIcon => _icon != null;

    private bool _isNew;

    /// <summary>Появилось с прошлого захода: подсвечивается до следующего запуска программы.</summary>
    public bool IsNew
    {
        get => _isNew;
        set
        {
            if (_isNew == value) return;
            _isNew = value;
            OnChanged();
        }
    }

    private bool _isMarked;

    /// <summary>Отмечено галочкой для пакетного удаления.</summary>
    public bool IsMarked
    {
        get => _isMarked;
        set
        {
            if (_isMarked == value) return;
            _isMarked = value;
            OnChanged();
        }
    }
    public bool HasNoIcon => _icon == null;

    /// <summary>Размер относительно самого тяжёлого приложения (0..1) — для полосы в списке.</summary>
    public double SizeRatio
    {
        get => _sizeRatio;
        set
        {
            if (Math.Abs(_sizeRatio - value) < 0.0005) return;
            _sizeRatio = value;
            OnChanged();
            OnChanged(nameof(SizeBarWidth));
        }
    }

    /// <summary>Ширина полосы размера в пикселях (полоса 90 px).</summary>
    public double SizeBarWidth => Math.Max(2, 90 * _sizeRatio);

    /// <summary>Доля от общего занятого места, % — для дуги в карточке.</summary>
    public double SharePercent
    {
        get => _sharePercent;
        set
        {
            _sharePercent = value;
            OnChanged();
            OnChanged(nameof(ShareText));
        }
    }

    public string ShareText => _sharePercent >= 10 ? $"{_sharePercent:0}" : _sharePercent >= 0.1 ? $"{_sharePercent:0.0}" : "<0.1";

    public string KindText => IsStoreApp ? "Microsoft Store" : Kind == AppKind.Game ? "Игра / лаунчер" : "Программа";
    public string SizeText => SizeBytes > 0 ? Fmt.Size(SizeBytes) : "—";
    public string DateText => InstallDate is { } d
        ? (d.TimeOfDay == TimeSpan.Zero ? d.ToString("dd.MM.yyyy") : d.ToString("dd.MM.yyyy HH:mm"))
        : "—";
    public string PublisherText => string.IsNullOrWhiteSpace(Publisher) ? "—" : Publisher;
    public string VersionText => string.IsNullOrWhiteSpace(Version) ? "—" : Version;
    public string LocationText => string.IsNullOrWhiteSpace(InstallLocation) ? "не указана" : InstallLocation;
    public string UninstallText => IsStoreApp
        ? "Microsoft Store — удаление пакета " + PackageFullName
        : string.IsNullOrWhiteSpace(UninstallString) ? "нет — удалю файлы сам" : UninstallString;
    public string RegistryText => string.IsNullOrWhiteSpace(RegistryDisplay) ? "—" : RegistryDisplay;
    public bool HasUninstaller => IsStoreApp || !string.IsNullOrWhiteSpace(UninstallString);

    public string Initial
    {
        get
        {
            foreach (var ch in Name)
                if (char.IsLetterOrDigit(ch)) return char.ToUpperInvariant(ch).ToString();
            return "?";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
