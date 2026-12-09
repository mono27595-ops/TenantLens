using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TenantLens.Services;

/// <summary>
/// Remembers the connection settings between launches, in %LOCALAPPDATA%\TenantLens\config.json.
/// The Tenant ID, Client ID and certificate path are not secrets. The certificate password is encrypted with
/// Windows (DPAPI), so only the same Windows user on the same PC can read it.
/// </summary>
public sealed class AppConfig
{
    // Ties the encrypted password to this app, so another program cannot just ask DPAPI to decrypt it by accident.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TenantLens certificate password");

    public string? TenantId { get; set; }
    public string? ClientId { get; set; }
    public string? CertificatePath { get; set; }
    private string? ProtectedPassword { get; set; }

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TenantLens", "config.json");

    public string CertificatePassword
    {
        get
        {
            if (string.IsNullOrEmpty(ProtectedPassword))
            {
                return string.Empty;
            }

            try
            {
                var bytes = ProtectedData.Unprotect(Convert.FromBase64String(ProtectedPassword), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                // Saved by another Windows user or on another PC.
                return string.Empty;
            }
        }
        set => ProtectedPassword = string.IsNullOrEmpty(value)
            ? null
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));
    }

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject json)
            {
                return new AppConfig
                {
                    TenantId = (string?)json["TenantId"],
                    ClientId = (string?)json["ClientId"],
                    CertificatePath = (string?)json["CertificatePath"],
                    ProtectedPassword = (string?)json["CertificatePassword"]
                };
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
                ["CertificatePassword"] = ProtectedPassword
            };
            File.WriteAllText(FilePath, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember the settings must not stop the app.
        }
    }
}
