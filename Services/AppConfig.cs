using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TenantLens.Services;

/// <summary>
/// Remembers the connection settings between launches, in %LOCALAPPDATA%\TenantLens\config.json.
/// The Tenant ID, Client ID and certificate thumbprint are not secrets: the certificate's key stays in the TPM or
/// with Windows Hello.
/// In secure mode, the default, a connection lasts one query.
/// </summary>
public sealed class AppConfig
{
    public string? TenantId { get; set; }
    public string? ClientId { get; set; }
    /// <summary>
    /// The thumbprint of the certificate in the current user's Windows certificate store, with its key in the TPM or
    /// kept by Windows Hello.
    /// </summary>
    public string? CertificateThumbprint { get; set; }

    /// <summary>The app's colors: "System" (the default, matching Windows), "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";

    /// <summary>
    /// The products the tenant uses (see <see cref="Services.Products"/>), or null until the admin has chosen them,
    /// so the app asks at start.
    /// </summary>
    public List<string>? Products { get; set; }

    /// <summary>
    /// Secure mode: the connection lasts one query, so no sign-in or token is kept between queries, and the app has no
    /// Connect button. Null until the admin has chosen, so the app asks at start; until then it counts as on.
    /// </summary>
    public bool? SecureMode { get; set; }

    /// <summary>True unless the admin chose to stay connected: secure mode is the default.</summary>
    public bool IsSecure => SecureMode != false;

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
                    CertificateThumbprint = Thumbprint(json[nameof(CertificateThumbprint)]),
                    Theme = (string?)json[nameof(Theme)] is ("Light" or "Dark") and var theme ? theme : "System",
                    Products = json[nameof(Products)] is JsonArray products
                        ? Services.Products.Known(products.Select(p => p?.GetValueKind() == JsonValueKind.String ? (string?)p : null).OfType<string>())
                        : null,
                    SecureMode = json[nameof(SecureMode)] is JsonValue secure && secure.GetValueKind() is JsonValueKind.True or JsonValueKind.False
                        ? secure.GetValue<bool>()
                        : null
                };

                // Earlier versions saved the certificate password, and later the path of a .pfx file, which is no
                // longer used. Rewrite the file without them.
                if (json.ContainsKey("CertificatePassword") || json.ContainsKey("CertificatePath"))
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

    /// <summary>A thumbprint as saved: 40 hexadecimal characters (SHA-1), or null for anything else.</summary>
    private static string? Thumbprint(JsonNode? node) =>
        node?.GetValueKind() == JsonValueKind.String && (string?)node is { Length: 40 } text && text.All(char.IsAsciiHexDigit)
            ? text.ToUpperInvariant()
            : null;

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
                [nameof(CertificateThumbprint)] = CertificateThumbprint,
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
