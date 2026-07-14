using System.Text.Json;

namespace SystematiqTimeReporter.Core;

/// <summary>
/// Läser och skriver settings.json. Filen ligger bredvid exe-filen (körkatalogen).
/// Innehåller alla inställningar UTOM hemligheter (token/lösen) som lagras i
/// Windows Credential Manager via <see cref="CredentialStore"/>.
/// </summary>
public class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public string SettingsPath { get; }

    /// <summary>Sant om senaste Load() skapade en ny settings.json med standardvärden.</summary>
    public bool CreatedDefaults { get; private set; }

    public ConfigService(string? settingsPath = null)
    {
        SettingsPath = settingsPath ?? Path.Combine(AppPaths.BaseDir, "settings.json");
    }

    public AppSettings Load()
    {
        CreatedDefaults = false;
        if (!File.Exists(SettingsPath))
        {
            // Ingen config-fil – skapa en med standardvärden bredvid programmet.
            var defaults = new AppSettings();
            Save(defaults);
            CreatedDefaults = true;
            return defaults;
        }

        try
        {
            var json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            Migrate(settings);
            return settings;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Kunde inte läsa {SettingsPath}: {ex.Message}", ex);
        }
    }

    /// <summary>Fyller i nya nycklar (t.ex. läsbara namn-kolumner) i äldre settings.json.</summary>
    private static void Migrate(AppSettings s)
    {
        var defaults = new CsvSettings().ColumnMapping;
        foreach (var (key, value) in defaults)
            if (!s.Csv.ColumnMapping.ContainsKey(key))
                s.Csv.ColumnMapping[key] = value;
    }

    public void Save(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(SettingsPath, json);
    }
}

/// <summary>Centrala sökvägar – allt relativt exe-filen så logg/ och raport/ hamnar bredvid den.</summary>
public static class AppPaths
{
    public static string BaseDir => AppContext.BaseDirectory;

    public static string LogDir(AppSettings s) => ResolveUnderBase(s.Paths.LogDir);
    public static string ReportDir(AppSettings s) => ResolveUnderBase(s.Paths.ReportDir);

    private static string ResolveUnderBase(string dir)
        => Path.IsPathRooted(dir) ? dir : Path.Combine(BaseDir, dir);
}
