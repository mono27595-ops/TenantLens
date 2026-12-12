using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Services;
using Xunit;

namespace TenantLens.Tests;

/// <summary>Certificate handling and the not-connected state. Signing in needs a real tenant and is not tested here.</summary>
public sealed class AppOnlyAuthServiceTests : IDisposable
{
    private const string Password = "Correct horse battery staple";
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string CreatePfx(DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Tenant Lens Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(notBefore, notAfter);
        var path = _folder.File(Guid.NewGuid().ToString("N") + ".pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx, Password));
        return path;
    }

    [Fact]
    public void LoadCertificate_opens_a_valid_pfx_with_its_private_key()
    {
        var path = CreatePfx(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddMonths(6));

        using var certificate = AppOnlyAuthService.LoadCertificate(path, Password);

        Assert.True(certificate.HasPrivateKey);
        Assert.Equal("CN=Tenant Lens Test", certificate.Subject);
    }

    [Fact]
    public void LoadCertificate_rejects_a_wrong_password()
    {
        var path = CreatePfx(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddMonths(6));

        Assert.ThrowsAny<CryptographicException>(() => AppOnlyAuthService.LoadCertificate(path, "wrong"));
    }

    [Fact]
    public void LoadCertificate_rejects_an_expired_certificate()
    {
        var path = CreatePfx(DateTimeOffset.Now.AddMonths(-7), DateTimeOffset.Now.AddDays(-1));

        var error = Assert.ThrowsAny<CryptographicException>(() => AppOnlyAuthService.LoadCertificate(path, Password));

        Assert.Contains("expired", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadCertificate_rejects_a_cer_file_without_the_private_key()
    {
        var pfx = CreatePfx(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddMonths(6));
        using var withKey = AppOnlyAuthService.LoadCertificate(pfx, Password);
        var cer = _folder.File("TenantLens.cer");
        File.WriteAllBytes(cer, withKey.Export(X509ContentType.Cert));

        var error = Assert.ThrowsAny<CryptographicException>(() => AppOnlyAuthService.LoadCertificate(cer, string.Empty));

        Assert.Contains("no private key", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadCertificate_rejects_a_file_that_is_not_a_certificate()
    {
        var path = _folder.File("notes.pfx");
        File.WriteAllText(path, "not a certificate");

        Assert.ThrowsAny<CryptographicException>(() => AppOnlyAuthService.LoadCertificate(path, Password));
    }

    [Fact]
    public async Task A_new_service_is_not_connected_and_gives_no_token()
    {
        var service = new AppOnlyAuthService();

        Assert.False(service.IsConnected);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetTokenAsync(AppOnlyAuthService.GraphResource, CancellationToken.None));
        Assert.Contains("Connect", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Disconnect_without_a_connection_does_nothing()
    {
        var service = new AppOnlyAuthService();

        service.Disconnect();
        service.Disconnect();

        Assert.False(service.IsConnected);
    }
}
