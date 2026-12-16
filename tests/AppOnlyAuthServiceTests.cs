using System;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Services;
using Xunit;

namespace TenantLens.Tests;

/// <summary>
/// Choosing certificates from the store, and the not-connected state. Certificates are made in memory, so the user's
/// store is never touched; signing in needs a real tenant and a TPM, and is not tested here.
/// </summary>
public sealed class AppOnlyAuthServiceTests
{
    [Fact]
    public async Task A_new_service_is_not_connected_and_gives_no_token()
    {
        var service = new AppOnlyAuthService();

        Assert.False(service.IsConnected);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetTokenAsync(AppOnlyAuthService.GraphResource, CancellationToken.None));
        Assert.Contains("connect", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Disconnect_without_a_connection_does_nothing()
    {
        var service = new AppOnlyAuthService();

        service.Disconnect();
        service.Disconnect();

        Assert.False(service.IsConnected);
    }

    private static X509Certificate2 CreateInMemory(string name, DateTimeOffset notBefore, DateTimeOffset notAfter, bool withKey = true)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + name, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var certificate = request.CreateSelfSigned(notBefore, notAfter);
        if (withKey)
        {
            return certificate;
        }

        using (certificate)
        {
            return X509CertificateLoader.LoadCertificate(certificate.Export(X509ContentType.Cert));
        }
    }

    [Fact]
    public void Select_returns_a_copy_of_the_certificate_with_the_thumbprint_in_any_case()
    {
        var now = DateTime.Now;
        using var other = CreateInMemory("Other", now.AddDays(-1), now.AddMonths(6));
        using var wanted = CreateInMemory("Tenant Lens", now.AddDays(-1), now.AddMonths(6));
        var collection = new X509Certificate2Collection { other, wanted };

        using var selected = AppOnlyAuthService.Select(collection, wanted.Thumbprint.ToLowerInvariant(), now, _ => KeyProtection.Tpm);

        Assert.Equal(wanted.Thumbprint, selected.Thumbprint);
        Assert.True(selected.HasPrivateKey);
        Assert.NotSame(wanted, selected);
    }

    [Fact]
    public void Select_says_when_the_certificate_is_no_longer_in_the_store()
    {
        var error = Assert.ThrowsAny<CryptographicException>(() =>
            AppOnlyAuthService.Select(new X509Certificate2Collection(), "EDD475672106EB9C25820B0A0BD17EBB8B914876", DateTime.Now, _ => KeyProtection.Tpm));

        Assert.Contains("no longer in your Windows certificate store", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Select_rejects_a_certificate_without_its_private_key()
    {
        var now = DateTime.Now;
        using var certificate = CreateInMemory("Tenant Lens", now.AddDays(-1), now.AddMonths(6), withKey: false);

        var error = Assert.ThrowsAny<CryptographicException>(() =>
            AppOnlyAuthService.Select(new X509Certificate2Collection(certificate), certificate.Thumbprint, now, _ => KeyProtection.Tpm));

        Assert.Contains("no private key", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Select_rejects_an_expired_certificate()
    {
        var now = DateTime.Now;
        using var certificate = CreateInMemory("Tenant Lens", now.AddMonths(-7), now.AddDays(-1));

        var error = Assert.ThrowsAny<CryptographicException>(() =>
            AppOnlyAuthService.Select(new X509Certificate2Collection(certificate), certificate.Thumbprint, now, _ => KeyProtection.Tpm));

        Assert.Contains("expired", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Select_rejects_a_certificate_that_is_not_valid_yet()
    {
        var now = DateTime.Now;
        using var certificate = CreateInMemory("Tenant Lens", now.AddDays(1), now.AddMonths(6));

        var error = Assert.ThrowsAny<CryptographicException>(() =>
            AppOnlyAuthService.Select(new X509Certificate2Collection(certificate), certificate.Thumbprint, now, _ => KeyProtection.Tpm));

        Assert.Contains("valid only from", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Select_rejects_a_certificate_whose_key_is_neither_in_the_TPM_nor_kept_by_Windows_Hello()
    {
        var now = DateTime.Now;
        using var certificate = CreateInMemory("Tenant Lens", now.AddDays(-1), now.AddMonths(6));

        var error = Assert.ThrowsAny<CryptographicException>(() =>
            AppOnlyAuthService.Select(new X509Certificate2Collection(certificate), certificate.Thumbprint, now, _ => KeyProtection.None));

        Assert.Contains("neither in the TPM nor protected by Windows Hello", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Usable_lists_only_valid_certificates_with_a_private_key_latest_expiry_first()
    {
        var now = DateTime.Now;
        using var soon = CreateInMemory("Soon", now.AddDays(-1), now.AddMonths(1));
        using var later = CreateInMemory("Later", now.AddDays(-1), now.AddMonths(6));
        using var expired = CreateInMemory("Expired", now.AddMonths(-7), now.AddDays(-1));
        using var future = CreateInMemory("Future", now.AddDays(1), now.AddMonths(6));
        using var noKey = CreateInMemory("No key", now.AddDays(-1), now.AddMonths(6), withKey: false);

        var usable = AppOnlyAuthService.Usable(new X509Certificate2Collection { soon, later, expired, future, noKey }, now, _ => KeyProtection.Tpm);

        Assert.Equal(new[] { "Later", "Soon" }, usable.Select(c => c.Subject));
        Assert.Equal(later.Thumbprint, usable[0].Thumbprint);
    }

    [Fact]
    public void Usable_keeps_TPM_and_Windows_Hello_keys_TPM_first_and_leaves_out_unprotected_ones()
    {
        var now = DateTime.Now;
        using var hello = CreateInMemory("Hello", now.AddDays(-1), now.AddMonths(9));
        using var tpm = CreateInMemory("In TPM", now.AddDays(-1), now.AddMonths(6));
        using var software = CreateInMemory("Software key", now.AddDays(-1), now.AddMonths(6));

        var usable = AppOnlyAuthService.Usable(new X509Certificate2Collection { hello, tpm, software }, now,
            c => c.Thumbprint == tpm.Thumbprint ? KeyProtection.Tpm : c.Thumbprint == hello.Thumbprint ? KeyProtection.WindowsHello : KeyProtection.None);

        Assert.Equal(new[] { "In TPM", "Hello" }, usable.Select(c => c.Subject));
        Assert.Equal(new[] { KeyProtection.Tpm, KeyProtection.WindowsHello }, usable.Select(c => c.Protection));
    }

    [Fact]
    public void Usable_leaves_out_certificates_whose_key_is_not_RSA()
    {
        var now = DateTime.Now;
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var elliptic = new CertificateRequest("CN=Elliptic", ecdsa, HashAlgorithmName.SHA256).CreateSelfSigned(now.AddDays(-1), now.AddMonths(6));
        using var rsa = CreateInMemory("RSA", now.AddDays(-1), now.AddMonths(6));

        var usable = AppOnlyAuthService.Usable(new X509Certificate2Collection { elliptic, rsa }, now, _ => KeyProtection.Tpm);

        Assert.Equal(new[] { "RSA" }, usable.Select(c => c.Subject));
    }

    [Fact]
    public void FromStore_disposes_the_certificates_it_read_and_the_selected_copy_stays_usable()
    {
        var now = DateTime.Now;
        var other = CreateInMemory("Other", now.AddDays(-1), now.AddMonths(6));
        var wanted = CreateInMemory("Tenant Lens", now.AddDays(-1), now.AddMonths(6));
        var thumbprint = wanted.Thumbprint;

        using var selected = AppOnlyAuthService.FromStore(
            () => new X509Certificate2Collection { other, wanted },
            certificates => AppOnlyAuthService.Select(certificates, thumbprint, now, _ => KeyProtection.Tpm));

        Assert.Equal(IntPtr.Zero, other.Handle);
        Assert.Equal(IntPtr.Zero, wanted.Handle);
        Assert.Equal(thumbprint, selected.Thumbprint);
        using var key = selected.GetRSAPrivateKey()!;
        var data = new byte[] { 1, 2, 3 };
        var signature = key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        Assert.True(key.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
    }

    [Fact]
    public void FromStore_disposes_the_certificates_also_when_the_choice_fails()
    {
        var now = DateTime.Now;
        var certificate = CreateInMemory("Tenant Lens", now.AddDays(-1), now.AddMonths(6));

        Assert.ThrowsAny<CryptographicException>(() => AppOnlyAuthService.FromStore(
            () => new X509Certificate2Collection(certificate),
            certificates => AppOnlyAuthService.Select(certificates, "EDD475672106EB9C25820B0A0BD17EBB8B914876", now, _ => KeyProtection.Tpm)));

        Assert.Equal(IntPtr.Zero, certificate.Handle);
    }

    [Theory]
    [InlineData("Microsoft Platform Crypto Provider", KeyProtection.Tpm)]
    [InlineData("microsoft platform crypto provider", KeyProtection.Tpm)]
    [InlineData("Microsoft Passport Key Storage Provider", KeyProtection.WindowsHello)]
    [InlineData("Microsoft Software Key Storage Provider", KeyProtection.None)]
    [InlineData("Microsoft Smart Card Key Storage Provider", KeyProtection.None)]
    [InlineData(null, KeyProtection.None)]
    public void The_key_provider_decides_the_protection(string? provider, KeyProtection expected)
    {
        Assert.Equal(expected, AppOnlyAuthService.ProtectionOf(provider));
    }

    [Fact]
    public void A_key_made_in_memory_is_not_protected()
    {
        using var certificate = CreateInMemory("Tenant Lens", DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddMonths(6));

        Assert.Equal(KeyProtection.None, AppOnlyAuthService.ProtectionOf(certificate));
    }

    [Theory]
    [InlineData(KeyProtection.Tpm, "Tenant Lens - expires 2027-06-30 - key in TPM - EDD475672106EB9C25820B0A0BD17EBB8B914876")]
    [InlineData(KeyProtection.WindowsHello, "Tenant Lens - expires 2027-06-30 - Windows Hello - EDD475672106EB9C25820B0A0BD17EBB8B914876")]
    public void A_store_certificate_is_labelled_with_its_expiry_protection_and_thumbprint(KeyProtection protection, string label)
    {
        var certificate = new StoreCertificate("EDD475672106EB9C25820B0A0BD17EBB8B914876", "Tenant Lens", new DateTime(2027, 6, 30), protection);

        Assert.Equal(label, certificate.Label);
    }
}
