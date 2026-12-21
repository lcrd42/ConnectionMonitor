using System.Text.Json;

namespace ConnectionMonitor.App.Services;

/// <summary>
/// Preferenze dell'app, salvate in %AppData%\ConnectionMonitor\app-settings.json.
/// <see cref="Theme"/>: "Light", "Dark" o null (segue Windows); <see cref="Language"/>: null = lingua di Windows.
/// </summary>
public sealed record AppSettings(string? Language, string? Theme)
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ConnectionMonitor", "app-settings.json");

    public static AppSettings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(null, null)
                : new(null, null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new(null, null); // file illeggibile: si riparte dai valori predefiniti
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Non salvare le preferenze non deve bloccare l'app.
        }
    }
}
