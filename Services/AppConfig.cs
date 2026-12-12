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

    /// <summary>True when there was no settings file yet, so the app has not been started on this PC before.</summary>
    public bool IsFirstRun { get; private init; }

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TenantLens", "config.json");

    public static AppConfig Load() => Load(FilePath);

    /// <summary>Reads the settings from a given file. Tests use it with a temporary file.</summary>
    internal static AppConfig Load(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return new AppConfig { IsFirstRun = true };
        }

        try
        {
            if (JsonNode.Parse(File.ReadAllText(filePath)) is JsonObject json)
            {
                var config = new AppConfig
                {
                    TenantId = (string?)json[nameof(TenantId)],
                    ClientId = (string?)json[nameof(ClientId)],
                    CertificatePath = (string?)json[nameof(CertificatePath)],
                    Theme = (string?)json[nameof(Theme)] is ("Light" or "Dark") and var theme ? theme : "System"
                };

                // Earlier versions saved the certificate password. Rewrite the file without it.
                if (json.ContainsKey("CertificatePassword"))
                {
                    config.Save(filePath);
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

    public void Save() => Save(FilePath);

    internal void Save(string filePath)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            var json = new JsonObject
            {
                [nameof(TenantId)] = TenantId,
                [nameof(ClientId)] = ClientId,
                [nameof(CertificatePath)] = CertificatePath,
                [nameof(Theme)] = Theme
            };
            File.WriteAllText(filePath, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember the settings must not stop the app.
        }
    }
}
