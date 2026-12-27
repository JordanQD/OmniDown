using System.IO;
using System.Text.Json;
using OmniDown.Services.Storage;

namespace OmniDown.Services.Updating;

public sealed record AppUpdateSettings(
    bool AutoDownloadUpdates = true,
    bool ShowUpdateNotifications = true,
    long? LastUpdateCheckUnixSeconds = null);

public static class AppUpdateSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static string SettingsPath => Path.Combine(
        AppPaths.LocalDataDirectory,
        "update-settings.json");

    public static AppUpdateSettings Load()
    {
        try
        {
            string path = SettingsPath;
            if (!File.Exists(path))
            {
                return new AppUpdateSettings();
            }

            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AppUpdateSettings>(json, JsonOptions) ?? new AppUpdateSettings();
        }
        catch
        {
            return new AppUpdateSettings();
        }
    }

    public static void Save(AppUpdateSettings settings)
    {
        try
        {
            string path = SettingsPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempPath = path + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, JsonOptions));
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
        }
    }
}
