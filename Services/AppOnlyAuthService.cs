using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Identity.Client;

namespace TenantLens.Services;

/// <summary>
/// Signs in as an application with a certificate from a .pfx file.
/// Used only by the SharePoint access tab, which must read permissions on every site.
/// </summary>
public sealed class AppOnlyAuthService
{
    private IConfidentialClientApplication? _app;
    private (string ClientId, string TenantId, string Thumbprint) _configured;

    public void Configure(string clientId, string tenantId, X509Certificate2 certificate)
    {
        // Rebuilding the app would drop its token cache.
        var key = (clientId, tenantId, certificate.Thumbprint);
        if (_app is not null && _configured == key)
        {
            return;
        }

        _configured = key;
        _app = ConfidentialClientApplicationBuilder
            .Create(clientId)
            .WithAuthority(AzureCloudInstance.AzurePublic, tenantId)
            .WithCertificate(certificate)
            .Build();
    }

    /// <param name="resource">For example https://graph.microsoft.com or https://contoso.sharepoint.com</param>
    public async Task<string> GetTokenAsync(string resource, CancellationToken ct)
    {
        if (_app is null)
        {
            throw new InvalidOperationException("App sign-in is not configured.");
        }

        // MSAL keeps app tokens in memory and renews them when they expire, which matters for long scans.
        var result = await _app.AcquireTokenForClient(new[] { resource.TrimEnd('/') + "/.default" }).ExecuteAsync(ct);
        return result.AccessToken;
    }

    /// <summary>
    /// Loads a certificate with its private key from a .pfx file. The key is kept in memory only, not added
    /// to the Windows certificate store. Throws CryptographicException for a wrong password or an unusable file.
    /// </summary>
    public static X509Certificate2 LoadCertificate(string path, string password)
    {
        var certificate = new X509Certificate2(path, password, X509KeyStorageFlags.EphemeralKeySet);
        if (!certificate.HasPrivateKey)
        {
            certificate.Dispose();
            throw new CryptographicException("The file has no private key. Choose the .pfx file, not the .cer file.");
        }

        return certificate;
    }

    public static string Describe(X509Certificate2 certificate) =>
        $"{certificate.GetNameInfo(X509NameType.SimpleName, false)} · expires {certificate.NotAfter:yyyy-MM-dd} · thumbprint {certificate.Thumbprint[..8]}…";
}
