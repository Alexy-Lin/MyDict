using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyDict.Services;

public sealed class AppSettings : INotifyPropertyChanged
{
    public const int MaxHistory = 50;

    private bool _hotkeyEnabled = true;
    private TriggerKey _hotkeyKey = TriggerKey.Ctrl;
    private int _hotkeyIntervalMs = 400;
    private bool _clipboardMonitorEnabled;
    private bool _runAtStartup;

    public bool HotkeyEnabled { get => _hotkeyEnabled; set => Set(ref _hotkeyEnabled, value); }
    public TriggerKey HotkeyKey { get => _hotkeyKey; set => Set(ref _hotkeyKey, value); }
    public int HotkeyIntervalMs { get => _hotkeyIntervalMs; set => Set(ref _hotkeyIntervalMs, Math.Clamp(value, 200, 800)); }
    public bool ClipboardMonitorEnabled { get => _clipboardMonitorEnabled; set => Set(ref _clipboardMonitorEnabled, value); }

    /// <summary>Mirrors the registry Run key; not persisted in the JSON file.</summary>
    [JsonIgnore]
    public bool RunAtStartup { get => _runAtStartup; set => Set(ref _runAtStartup, value); }

    public bool CloseHintShown { get; set; }
    public List<string> History { get; set; } = new();

    public void AddHistory(string word)
    {
        History.RemoveAll(w => w.Equals(word, StringComparison.OrdinalIgnoreCase));
        History.Insert(0, word);
        if (History.Count > MaxHistory) History.RemoveRange(MaxHistory, History.Count - MaxHistory);
        OnPropertyChanged(nameof(History));
    }

    public void ClearHistory()
    {
        History.Clear();
        OnPropertyChanged(nameof(History));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
    }

    private void OnPropertyChanged(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyDict", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new AppSettings();
        }
        catch
        {
            // Corrupt settings file: start with defaults.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch { }
    }
}
