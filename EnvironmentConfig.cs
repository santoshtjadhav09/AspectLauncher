using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace EnvironmentLauncher;

public class EnvironmentEntry : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    // How many of this environment's tabs are loading right now. Drives the loading bar under its buttons.
    private int _loadingCount;
    [JsonIgnore] public bool IsLoading => _loadingCount > 0;

    public void SetTabLoading(bool started)
    {
        _loadingCount = Math.Max(0, _loadingCount + (started ? 1 : -1));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsLoading)));
    }

    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("url")] public string Url { get; set; } = "";

    // Optional. A colour name ("Green", "Orange") or hex code ("#D0C3F1").
    // If left out, Dev/Test/UAT/Prod get a default colour and anything else is grey.
    [JsonPropertyName("color")] public string? Color { get; set; }

    [JsonIgnore]
    public Brush ColorBrush
    {
        get
        {
            var value = string.IsNullOrWhiteSpace(Color) ? DefaultColor(Name) : Color!;
            try
            {
                var brush = (Brush)new BrushConverter().ConvertFromString(value)!;
                brush.Freeze();
                return brush;
            }
            catch
            {
                return Brushes.Gray;
            }
        }
    }

    // Black or white text, whichever reads better on the environment colour.
    [JsonIgnore]
    public Brush TextBrush =>
        ColorBrush is SolidColorBrush b && (0.299 * b.Color.R + 0.587 * b.Color.G + 0.114 * b.Color.B) > 150
            ? Brushes.Black
            : Brushes.White;

    private static string DefaultColor(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("dev")) return "#D0C3F1";   // green
        if (n.Contains("test") || n.Contains("qa")) return "#E5F9E5";  // amber
        if (n.Contains("uat") || n.Contains("stag")) return "#CEEEF8"; // purple
        if (n.Contains("prod") || n.Contains("live")) return "#FFD7EE"; // red
        return "#607D8B"; // grey
    }
}

public class EnvironmentConfig
{
    [JsonPropertyName("environments")] public List<EnvironmentEntry> Environments { get; set; } = new();

    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "environments.json");

    public static EnvironmentConfig Load()
    {
        if (!File.Exists(FilePath))
        {
            var sample = new EnvironmentConfig
            {
                Environments =
                {
                    new() { Name = "Dev", Url = "https://dev.example.com", Color = "#D0C3F1" },
                    new() { Name = "Test", Url = "https://test.example.com", Color = "#E5F9E5" },
                    new() { Name = "UAT", Url = "https://uat.example.com", Color = "#CEEEF8" },
                }
            };
            File.WriteAllText(FilePath, JsonSerializer.Serialize(sample, new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }));
            return sample;
        }

        var json = File.ReadAllText(FilePath);
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        return JsonSerializer.Deserialize<EnvironmentConfig>(json, options) ?? new EnvironmentConfig();
    }
}
