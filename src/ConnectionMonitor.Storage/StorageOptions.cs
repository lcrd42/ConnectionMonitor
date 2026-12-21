namespace ConnectionMonitor.Storage;

/// <summary>Sezione "Storage" di appsettings.json.</summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Percorso del file SQLite. Se vuoto: %ProgramData%\ConnectionMonitor\monitor.db</summary>
    public string DatabasePath { get; set; } = "";

    /// <summary>Per quanto tenere i campioni grezzi.</summary>
    public TimeSpan RawRetention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>Per quanto tenere gli aggregati a 1 minuto.</summary>
    public TimeSpan MinuteRollupRetention { get; set; } = TimeSpan.FromDays(90);

    public string ResolveDatabasePath() =>
        string.IsNullOrWhiteSpace(DatabasePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "ConnectionMonitor",
                "monitor.db")
            : Path.GetFullPath(DatabasePath);
}
