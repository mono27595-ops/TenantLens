using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Identity.Client;

namespace TenantLens.Services;

/// <summary>How a certificate's private key is protected. Tenant Lens uses only keys that are protected.</summary>
public enum KeyProtection
{
    /// <summary>A key Windows keeps in software without Windows Hello, or one that cannot be checked.</summary>
    None,

    /// <summary>The key is kept in the PC's TPM chip, so it cannot be copied off the PC.</summary>
    Tpm,

    /// <summary>The key is kept by Windows Hello, which asks for the user's PIN, face or fingerprint to use it.</summary>
    WindowsHello
}

/// <summary>A certificate in the current user's Windows certificate store whose private key is protected.</summary>
public sealed record StoreCertificate(string Thumbprint, string Subject, DateTime NotAfter, KeyProtection Protection)
{
    /// <summary>How the certificate is shown in lists: its name, expiry date, key protection and thumbprint.</summary>
    public string Label =>
        $"{Subject} - expires {NotAfter:yyyy-MM-dd} - {(Protection == KeyProtection.Tpm ? "key in TPM" : "Windows Hello")} - {Thumbprint}";
}

/// <summary>
/// Signs in as the application, with a certificate from the current user's Windows certificate store whose private
/// key is protected: kept in the PC's TPM, so it cannot be copied off the PC, or kept by Windows Hello, which asks
/// for the user's PIN, face or fingerprint. No password is needed.
/// No user signs in: every tab reads the tenant with the app registration's application permissions.
/// </summary>
public sealed class AppOnlyAuthService
{
    public const string GraphResource = "https://graph.microsoft.com";

    /// <summary>The Windows key storage provider that creates and keeps keys inside the TPM.</summary>
    public const string TpmProvider = "Microsoft Platform Crypto Provider";

    /// <summary>
    /// The Windows Hello key storage provider. Each use of its keys needs the user's Windows Hello gesture; the keys
    /// are in the TPM when the PC has one and Windows Hello is set to use it.
    /// </summary>
    public const string WindowsHelloProvider = "Microsoft Passport Key Storage Provider";

    /// <summary>
    /// The object identifier of RSA public keys. Only RSA certificates are listed, as the setup guide creates; reading
    /// the identifier opens no key.
    /// </summary>
    private const string RsaOid = "1.2.840.113549.1.1.1";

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

    /// <summary>Forgets the sign-in and its tokens, and releases the certificate.</summary>
    public void Disconnect()
    {
        _app = null;
        _certificate?.Dispose();
        _certificate = null;
    }

    /// <param name="resource">For example https://graph.microsoft.com or https://contoso.sharepoint.com</param>
    public async Task<string> GetTokenAsync(string resource, CancellationToken ct)
    {
        var app = _app ?? throw new InvalidOperationException("Not connected. Run a query to connect.");

        // MSAL keeps app tokens in memory and renews them when they expire, which matters for long scans.
        var result = await app.AcquireTokenForClient(new[] { resource.TrimEnd('/') + "/.default" }).ExecuteAsync(ct);
        return result.AccessToken;
    }

    /// <summary>
    /// The certificates in the current user's store that can sign Tenant Lens in: an RSA private key kept in the TPM
    /// or by Windows Hello, and not expired. Reading the list opens no key and asks for nothing.
    /// </summary>
    public static IReadOnlyList<StoreCertificate> ListStoreCertificates() =>
        FromStore(ReadPersonalStore, certificates => Usable(certificates, DateTime.Now, ProtectionOf));

    /// <summary>The usable certificates of a collection: TPM keys first, then by the latest expiry.</summary>
    internal static IReadOnlyList<StoreCertificate> Usable(
        X509Certificate2Collection certificates, DateTime now, Func<X509Certificate2, KeyProtection> protection) =>
        certificates
            .Where(c => c.HasPrivateKey && c.NotAfter >= now && c.NotBefore <= now && c.PublicKey.Oid.Value == RsaOid)
            .Select(c => new StoreCertificate(c.Thumbprint, c.GetNameInfo(X509NameType.SimpleName, false), c.NotAfter, protection(c)))
            .Where(c => c.Protection != KeyProtection.None)
            .OrderBy(c => c.Protection == KeyProtection.Tpm ? 0 : 1)
            .ThenByDescending(c => c.NotAfter)
            .ToList();

    /// <summary>How the certificate's private key is protected, from the key storage provider that holds it.</summary>
    internal static KeyProtection ProtectionOf(X509Certificate2 certificate)
    {
        try
        {
            // Reading which provider holds the key does not use the key, so it never asks for a PIN.
            using var key = certificate.GetRSAPrivateKey();
            return ProtectionOf((key as RSACng)?.Key.Provider?.Provider);
        }
        catch (CryptographicException)
        {
            return KeyProtection.None;
        }
    }

    /// <summary>The protection a key storage provider gives its keys.</summary>
    internal static KeyProtection ProtectionOf(string? provider) =>
        string.Equals(provider, TpmProvider, StringComparison.OrdinalIgnoreCase) ? KeyProtection.Tpm :
        string.Equals(provider, WindowsHelloProvider, StringComparison.OrdinalIgnoreCase) ? KeyProtection.WindowsHello :
        KeyProtection.None;

    /// <summary>
    /// Opens a certificate from the current user's store by its thumbprint. The key stays where Windows keeps it:
    /// Tenant Lens only asks Windows to sign with it, and for a Windows Hello key, Windows asks the user first.
    /// Throws CryptographicException when the certificate is gone, has no private key, has expired or its key is
    /// neither in the TPM nor kept by Windows Hello.
    /// </summary>
    public static X509Certificate2 LoadFromStore(string thumbprint) =>
        FromStore(ReadPersonalStore, certificates => Select(certificates, thumbprint, DateTime.Now, ProtectionOf));

    /// <summary>
    /// A copy of the certificate with this thumbprint, after checking it. The copy is the caller's to dispose, so the
    /// collection can be disposed whole.
    /// </summary>
    internal static X509Certificate2 Select(
        X509Certificate2Collection certificates, string thumbprint, DateTime now, Func<X509Certificate2, KeyProtection> protection)
    {
        var found = certificates.FirstOrDefault(c => string.Equals(c.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase))
            ?? throw new CryptographicException(
                "The certificate is no longer in your Windows certificate store (Current User > Personal). Choose another one in Settings.");
        if (!found.HasPrivateKey)
        {
            throw new CryptographicException("The certificate in the Windows store has no private key. Choose another one in Settings.");
        }
        if (found.NotAfter < now)
        {
            throw new CryptographicException($"The certificate expired on {found.NotAfter:yyyy-MM-dd}. Create a new one.");
        }
        if (found.NotBefore > now)
        {
            throw new CryptographicException($"The certificate is valid only from {found.NotBefore:yyyy-MM-dd HH:mm}. Wait until then, or choose another one in Settings.");
        }
        if (protection(found) == KeyProtection.None)
        {
            throw new CryptographicException(
                "The certificate's key is neither in the TPM nor protected by Windows Hello. Choose a certificate whose key is, in Settings.");
        }

        return new X509Certificate2(found);
    }

    /// <summary>
    /// Runs a function on certificates read from a store, then disposes them, also when the function throws. Tests
    /// pass certificates made in memory, so they never read the user's store.
    /// </summary>
    internal static T FromStore<T>(Func<X509Certificate2Collection> read, Func<X509Certificate2Collection, T> use)
    {
        var certificates = read();
        try
        {
            return use(certificates);
        }
        finally
        {
            foreach (var certificate in certificates)
            {
                certificate.Dispose();
            }
        }
    }

    /// <summary>The certificates of the current user's personal store (Current User > Personal), read-only.</summary>
    private static X509Certificate2Collection ReadPersonalStore()
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        return store.Certificates;
    }
}
