using System;
using System.IO;
using System.Text.Json;

namespace TenantLens.Services;

public sealed class AppConfig
{
    public string? TenantId { get; set; }
    public string? ClientId { get; set; }

    private static string PathFile => ConfigPath("TenantLens");

    // Settings saved before the app was renamed; read until the first save under the new name.
    private static string LegacyPathFile => ConfigPath("TenantEmailFinder");

    private static string ConfigPath(string folder) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), folder, "config.json");

    public static AppConfig Load()
    {
        try
        {
            var path = File.Exists(PathFile) ? PathFile : LegacyPathFile;
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
            }
        }
        catch
        {
        }

        return new AppConfig();
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(PathFile)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(PathFile, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
        }
    }
}
