using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TenantLens.Services;

/// <summary>
/// Remembers the connection settings between launches, in %LOCALAPPDATA%\TenantLens\config.json.
/// The Tenant ID, Client ID and certificate path are not secrets. The certificate password is never saved:
/// it is asked for at every connection, so the .pfx file alone cannot be used. In secure mode a connection lasts
/// one query.
/// </summary>
public sealed class AppConfig
{
    public string? TenantId { get; set; }
    public string? ClientId { get; set; }
    public string? CertificatePath { get; set; }

    /// <summary>The app's colors: "System" (the default, matching Windows), "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";

    /// <summary>
    /// The products the tenant uses (see <see cref="Services.Products"/>), or null until the admin has chosen them,
    /// so the app asks at start.
    /// </summary>
    public List<string>? Products { get; set; }

    /// <summary>
    /// Secure mode: the connection lasts one query, so the certificate password is asked for before every query and
    /// the opened certificate is not kept in memory between them. Null until the admin has chosen, so the app asks at start.
    /// </summary>
    public bool? SecureMode { get; set; }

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
                    Theme = (string?)json[nameof(Theme)] is ("Light" or "Dark") and var theme ? theme : "System",
                    Products = json[nameof(Products)] is JsonArray products
                        ? Services.Products.Known(products.Select(p => p?.GetValueKind() == JsonValueKind.String ? (string?)p : null).OfType<string>())
                        : null,
                    SecureMode = json[nameof(SecureMode)] is JsonValue secure && secure.GetValueKind() is JsonValueKind.True or JsonValueKind.False
                        ? secure.GetValue<bool>()
                        : null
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
                [nameof(Theme)] = Theme,
                [nameof(Products)] = Products is null ? null : new JsonArray(Products.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
                [nameof(SecureMode)] = SecureMode is { } secure ? JsonValue.Create(secure) : null
            };
            File.WriteAllText(filePath, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember the settings must not stop the app.
        }
    }
}
