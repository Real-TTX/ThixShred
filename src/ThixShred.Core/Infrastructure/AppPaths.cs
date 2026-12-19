namespace ThixShred.Core.Infrastructure;

/// <summary>
/// Where ThixShred keeps its files. Program files and user data are separate: updates and uninstalling never touch the
/// user data unless the user decides so. The queue and the log live in shred.db.
///   Windows: %LocalAppData%\ThixShred (database, settings, updates, logs, temporary files)
///   macOS:   ~/Library/Application Support/ThixShred
/// </summary>
public static class AppPaths
{
    /// <summary>Developers can point ThixShred to a separate folder (sample data, screenshots) with this variable.</summary>
    public const string DataDirectoryVariable = "THIXSHRED_DATA_DIR";

    private static string? _dataDirectoryOverride = NullIfEmpty(Environment.GetEnvironmentVariable(DataDirectoryVariable));

    public static string DataDirectory => _dataDirectoryOverride ?? Path.Combine(UserFolder(), AppInfo.ProductName);

    /// <summary>The jobs: the queue and the log of what was erased (SQLite).</summary>
    public static string DatabaseFile => Path.Combine(DataDirectory, "shred.db");

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    /// <summary>The person's own logo for the certificates (a copy, always PNG).</summary>
    public static string LogoFile => Path.Combine(DataDirectory, "certificate-logo.png");

    public static string UpdateDirectory => Path.Combine(DataDirectory, "updates");

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>Temporary files (a certificate on its way to the printer).</summary>
    public static string TempDirectory => Path.Combine(DataDirectory, "temp");

    /// <summary>True when a developer or a test pointed ThixShred to its own folder: it is then its own instance.</summary>
    public static bool HasOverride => _dataDirectoryOverride is not null;

    /// <summary>Tests use a temporary folder.</summary>
    internal static void UseDirectoryForTests(string? directory) => _dataDirectoryOverride = directory;

    private static string UserFolder() => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
