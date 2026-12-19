using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using MyDict.Services.Translation;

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

    // Full-text translation. The DeepSeek API key is deliberately NOT a setting: it lives in SecretStore.
    private TranslationEngine _translationEngine = TranslationEngine.Microsoft;
    private TranslationDirection _translationDirection = TranslationDirection.Auto;
    private bool _microsoftConsent;
    private bool _deepSeekConsent;
    private decimal _deepSeekMonthlyBudgetCny = 10m;
    private string? _deepSeekSpentMonth;
    private decimal _deepSeekSpentCny;

    public TranslationEngine TranslationEngine { get => _translationEngine; set => Set(ref _translationEngine, value); }
    public TranslationDirection TranslationDirection { get => _translationDirection; set => Set(ref _translationDirection, value); }

    /// <summary>The user agreed that selected text may be sent to Microsoft. Revocable in settings.</summary>
    public bool MicrosoftConsent { get => _microsoftConsent; set => Set(ref _microsoftConsent, value); }

    /// <summary>The user agreed that selected text may be sent to DeepSeek. Revocable in settings.</summary>
    public bool DeepSeekConsent { get => _deepSeekConsent; set => Set(ref _deepSeekConsent, value); }

    public decimal DeepSeekMonthlyBudgetCny
    {
        get => _deepSeekMonthlyBudgetCny;
        set => Set(ref _deepSeekMonthlyBudgetCny, Math.Clamp(Math.Round(value, 2), 0m, 10000m));
    }

    /// <summary>Month ("yyyy-MM") that <see cref="DeepSeekSpentCny"/> belongs to.</summary>
    public string? DeepSeekSpentMonth { get => _deepSeekSpentMonth; set => Set(ref _deepSeekSpentMonth, value); }

    /// <summary>Estimated DeepSeek spend for <see cref="DeepSeekSpentMonth"/>, from API usage (the bill is authoritative).</summary>
    public decimal DeepSeekSpentCny { get => _deepSeekSpentCny; set => Set(ref _deepSeekSpentCny, Math.Max(0m, value)); }

    private static string MonthKey(DateTime now) => now.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

    public decimal DeepSeekSpentThisMonth(DateTime now) => DeepSeekSpentMonth == MonthKey(now) ? DeepSeekSpentCny : 0m;

    public void AddDeepSeekCost(decimal cost, DateTime now)
    {
        string month = MonthKey(now);
        decimal current = DeepSeekSpentThisMonth(now);
        DeepSeekSpentMonth = month;
        DeepSeekSpentCny = current + cost;
    }

    public bool HasConsent(TranslationEngine engine) =>
        engine == TranslationEngine.DeepSeek ? DeepSeekConsent : MicrosoftConsent;

    public void SetConsent(TranslationEngine engine, bool value)
    {
        if (engine == TranslationEngine.DeepSeek) DeepSeekConsent = value;
        else MicrosoftConsent = value;
    }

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
