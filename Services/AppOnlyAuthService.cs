using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Identity.Client;

namespace TenantLens.Services;

/// <summary>
/// Signs in as the application, with a certificate from a password-protected .pfx file.
/// No user signs in: every tab reads the tenant with the app registration's application permissions.
/// </summary>
public sealed class AppOnlyAuthService
{
    public const string GraphResource = "https://graph.microsoft.com";

    private IConfidentialClientApplication? _app;
    private X509Certificate2? _certificate;

    public bool IsConnected => _app is not null;

    /// <summary>
    /// Signs in with the certificate and gets a Microsoft Graph token, to show at once whether the app registration
    /// accepts it. On success the service keeps the certificate until <see cref="Disconnect"/>; on failure it is disposed.
    /// </summary>
    public async Task ConnectAsync(string clientId, string tenantId, X509Certificate2 certificate, CancellationToken ct)
    {
        Disconnect();
        var app = ConfidentialClientApplicationBuilder
            .Create(clientId)
            .WithAuthority(AzureCloudInstance.AzurePublic, tenantId)
            .WithCertificate(certificate)
            .Build();

        try
        {
            await app.AcquireTokenForClient(new[] { GraphResource + "/.default" }).ExecuteAsync(ct);
        }
        catch
        {
            certificate.Dispose();
            throw;
        }

        _app = app;
        _certificate = certificate;
    }

    /// <summary>Forgets the sign-in and removes the certificate's private key from memory.</summary>
    public void Disconnect()
    {
        _app = null;
        _certificate?.Dispose();
        _certificate = null;
    }

    /// <param name="resource">For example https://graph.microsoft.com or https://contoso.sharepoint.com</param>
    public async Task<string> GetTokenAsync(string resource, CancellationToken ct)
    {
        var app = _app ?? throw new InvalidOperationException("Not connected. Select Connect first.");

        // MSAL keeps app tokens in memory and renews them when they expire, which matters for long scans.
        var result = await app.AcquireTokenForClient(new[] { resource.TrimEnd('/') + "/.default" }).ExecuteAsync(ct);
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
        if (certificate.NotAfter < DateTime.Now)
        {
            var expired = certificate.NotAfter;
            certificate.Dispose();
            throw new CryptographicException($"The certificate expired on {expired:yyyy-MM-dd}. Create a new one.");
        }

        return certificate;
    }
}
