using System.ComponentModel;
using System.Runtime.CompilerServices;
using ByeByeBit.Core;
using Microsoft.Win32;

namespace ByeByeBit.Models;

public enum LeftoverKind
{
    Folder,
    FolderContents,
    File,
    FileGroup,
    Shortcut,
    RegistryKey,
    RegistryValue,
    Service,
    ScheduledTask,
}

/// <summary>Порядок значений = порядок групп в предпросмотре.</summary>
public enum LeftoverCategory
{
    Files = 0,
    Cache = 1,
    Shortcuts = 2,
    Registry = 3,
    ServicesTasks = 4,
    SharedGpuCache = 5,
    ProtectedSaves = 6,
}

/// <summary>Найденный хвост: папка, файл, ключ реестра, служба или задача.</summary>
public sealed class LeftoverItem : INotifyPropertyChanged
{
    private bool _isChecked;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;
            _isChecked = value;
            OnChanged();
        }
    }

    public LeftoverKind Kind { get; init; }
    public LeftoverCategory Category { get; init; }

    /// <summary>Путь в файловой системе (для папок/файлов/групп/ярлыков).</summary>
    public string Path { get; init; } = "";

    /// <summary>Файлы группы (для FileGroup).</summary>
    public List<string> Files { get; init; } = new();

    public RegistryHive Hive { get; init; }
    public string SubKey { get; init; } = "";
    public string? ValueName { get; init; }
    public string ServiceName { get; init; } = "";
    public string TaskPath { get; init; } = "";
    public long SizeBytes { get; init; }
    public string Note { get; init; } = "";
    public bool IsProtected { get; init; }

    /// <summary>Пользователь включил защищённый пункт после отдельного предупреждения.</summary>
    public bool ProtectionOverridden { get; set; }

    public string Display { get; init; } = "";

    public bool IsFileSystem => Kind is LeftoverKind.Folder or LeftoverKind.FolderContents or LeftoverKind.File
        or LeftoverKind.FileGroup or LeftoverKind.Shortcut;

    public string CategoryTitle => Category switch
    {
        LeftoverCategory.Files => "Файлы и папки",
        LeftoverCategory.Cache => "Кэш, логи, дампы и временные файлы",
        LeftoverCategory.Shortcuts => "Ярлыки (Рабочий стол и «Пуск»)",
        LeftoverCategory.Registry => "Реестр",
        LeftoverCategory.ServicesTasks => "Службы и задачи планировщика",
        LeftoverCategory.SharedGpuCache => "Общий кэш шейдеров GPU и движков (необязательно)",
        LeftoverCategory.ProtectedSaves => "Защищённые сохранения и профили (по умолчанию НЕ удаляются)",
        _ => "Прочее",
    };

    public string KindText => Kind switch
    {
        LeftoverKind.Folder => "Папка",
        LeftoverKind.FolderContents => "Содержимое папки",
        LeftoverKind.File => "Файл",
        LeftoverKind.FileGroup => "Файлы",
        LeftoverKind.Shortcut => "Ярлык",
        LeftoverKind.RegistryKey => "Ключ реестра",
        LeftoverKind.RegistryValue => "Значение реестра",
        LeftoverKind.Service => "Служба",
        LeftoverKind.ScheduledTask => "Задача планировщика",
        _ => "Объект",
    };

    /// <summary>Значок из шрифта Segoe Fluent Icons / Segoe MDL2 Assets.</summary>
    public string Glyph
    {
        get
        {
            if (IsProtected) return "";
            return Kind switch
            {
                LeftoverKind.Folder => "",
                LeftoverKind.FolderContents => "",
                LeftoverKind.File => "",
                LeftoverKind.FileGroup => "",
                LeftoverKind.Shortcut => "",
                LeftoverKind.RegistryKey => "",
                LeftoverKind.RegistryValue => "",
                LeftoverKind.Service => "",
                LeftoverKind.ScheduledTask => "",
                _ => "",
            };
        }
    }

    public string SizeText => SizeBytes > 0 ? Fmt.Size(SizeBytes) : "";
    public string NoteLine => KindText + " · " + Note;

    public string Key => Kind switch
    {
        LeftoverKind.RegistryKey or LeftoverKind.RegistryValue => $"R|{Hive}|{SubKey}|{ValueName}".ToLowerInvariant(),
        LeftoverKind.Service => "S|" + ServiceName.ToLowerInvariant(),
        LeftoverKind.ScheduledTask => "T|" + TaskPath.ToLowerInvariant(),
        LeftoverKind.FileGroup => "G|" + Path.ToLowerInvariant(),
        LeftoverKind.FolderContents => "C|" + Path.ToLowerInvariant(),
        _ => "F|" + Path.ToLowerInvariant(),
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
