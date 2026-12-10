using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TenantLens.Services;

/// <summary>
/// Remembers the connection settings between launches, in %LOCALAPPDATA%\TenantLens\config.json.
/// The Tenant ID, Client ID and certificate path are not secrets. The certificate password is never saved:
/// it is asked for at every connection, so the .pfx file alone cannot be used.
/// </summary>
public sealed class AppConfig
{
    public string? TenantId { get; set; }
    public string? ClientId { get; set; }
    public string? CertificatePath { get; set; }

    /// <summary>The app's colors: "System" (the default, matching Windows), "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TenantLens", "config.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject json)
            {
                var config = new AppConfig
                {
                    TenantId = (string?)json["TenantId"],
                    ClientId = (string?)json["ClientId"],
                    CertificatePath = (string?)json["CertificatePath"],
                    Theme = (string?)json["Theme"] is "Light" or "Dark" ? (string)json["Theme"]! : "System"
                };

                // Earlier versions saved the certificate password. Rewrite the file without it.
                if (json.ContainsKey("CertificatePassword"))
                {
                    config.Save();
                }

                return config;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            // A damaged or unreadable file just means the settings start empty.
        }

        return new AppConfig();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var json = new JsonObject
            {
                ["TenantId"] = TenantId,
                ["ClientId"] = ClientId,
                ["CertificatePath"] = CertificatePath,
                ["Theme"] = Theme
            };
            File.WriteAllText(FilePath, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember the settings must not stop the app.
        }
    }
}
