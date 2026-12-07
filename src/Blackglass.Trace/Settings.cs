using System.IO;
using System.Text.Json;

namespace Blackglass.Trace;

/// <summary>
/// Remembered window layout and recent files. Loading never fails: a missing, damaged or
/// out-of-date file simply gives the defaults, so bad settings can never stop the app starting.
/// </summary>
/// <summary>A filter kept in the filter list.</summary>
internal sealed class SavedFilter
{
    public string Text { get; set; } = string.Empty;

    /// <summary>The column the text is matched against.</summary>
    public Blackglass.Trace.Core.FilterField Field { get; set; }


    /// <summary>True to hide matching entries, false to show only matching entries.</summary>
    public bool Hide { get; set; }

    public bool Enabled { get; set; } = true;
}

internal sealed class Settings
{
    private const int MaxRecentFiles = 15;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public List<string> RecentFiles { get; set; } = [];

    public double? Left { get; set; }

    public double? Top { get; set; }

    public double Width { get; set; } = 1100;

    public double Height { get; set; } = 700;

    public bool Maximized { get; set; }

    public double DetailsHeight { get; set; } = 150;

    public double SidePaneWidth { get; set; } = 260;

    public List<SavedFilter> Filters { get; set; } = [];

    /// <summary>Whether side-by-side tabs start with their two panes lined up by time.</summary>
    public bool AlignByTime { get; set; } = true;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Blackglass",
        "Trace",
        "settings.json");

    public static Settings Load()
    {
        Settings settings;
        try
        {
            settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or System.Security.SecurityException)
        {
            settings = new Settings();
        }

        settings.Sanitise();
        return settings;
    }

    public void Save()
    {
        try
        {
            string path = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            // Not being able to remember the layout is not worth interrupting anyone for.
        }
    }

    public void AddRecent(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > MaxRecentFiles)
        {
            RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
        }
    }

    public void RemoveRecent(string path) =>
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

    private void Sanitise()
    {
        // Paths are only cleaned up as text here. They are never touched on disk at startup:
        // a recent file on a network share that has gone away must not slow down or break launch.
        RecentFiles = [.. (RecentFiles ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxRecentFiles)];

        Width = Valid(Width, 480, 10000) ? Width : 1100;
        Height = Valid(Height, 300, 10000) ? Height : 700;
        DetailsHeight = Valid(DetailsHeight, 40, 5000) ? DetailsHeight : 150;
        SidePaneWidth = Valid(SidePaneWidth, 150, 2000) ? SidePaneWidth : 260;
        Filters = [.. (Filters ?? []).Where(f => f is not null && !string.IsNullOrEmpty(f.Text)).Take(100)];
        if (Left is double left && !Valid(left, -50000, 50000))
        {
            Left = null;
        }

        if (Top is double top && !Valid(top, -50000, 50000))
        {
            Top = null;
        }
    }

    private static bool Valid(double value, double min, double max) =>
        double.IsFinite(value) && value >= min && value <= max;
}
