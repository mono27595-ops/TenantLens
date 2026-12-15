using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TenantLens.Services;
using Xunit;

namespace TenantLens.Tests;

/// <summary>Uses a temporary file; the user's real settings in %LOCALAPPDATA% are never touched.</summary>
public sealed class AppConfigTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly string _file;

    public AppConfigTests() => _file = _folder.File(Path.Combine("TenantLens", "config.json"));

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Without_a_file_the_settings_start_empty()
    {
        var config = AppConfig.Load(_file);

        Assert.Null(config.TenantId);
        Assert.Null(config.ClientId);
        Assert.Null(config.CertificateThumbprint);
        Assert.Equal("System", config.Theme);
        Assert.True(config.IsFirstRun);
        Assert.True(config.IsSecure);
    }

    [Fact]
    public void Saving_empty_settings_ends_the_first_run()
    {
        AppConfig.Load(_file).Save(_file);

        var config = AppConfig.Load(_file);

        Assert.False(config.IsFirstRun);
        Assert.Null(config.TenantId);
    }

    [Fact]
    public void Saved_settings_are_loaded_again()
    {
        new AppConfig { TenantId = "contoso.onmicrosoft.com", ClientId = "0c1a2b3c-4d5e-6f70-8192-a3b4c5d6e7f8", CertificateThumbprint = "EDD475672106EB9C25820B0A0BD17EBB8B914876", Theme = "Dark" }
            .Save(_file);

        var config = AppConfig.Load(_file);

        Assert.Equal("contoso.onmicrosoft.com", config.TenantId);
        Assert.Equal("0c1a2b3c-4d5e-6f70-8192-a3b4c5d6e7f8", config.ClientId);
        Assert.Equal("EDD475672106EB9C25820B0A0BD17EBB8B914876", config.CertificateThumbprint);
        Assert.Equal("Dark", config.Theme);
        Assert.False(config.IsFirstRun);
    }

    [Fact]
    public void The_pfx_path_saved_by_an_earlier_version_is_removed_from_the_file()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, """{"TenantId":"contoso.onmicrosoft.com","CertificatePath":"C:\\certs\\TenantLens.pfx"}""");

        var config = AppConfig.Load(_file);

        Assert.Equal("contoso.onmicrosoft.com", config.TenantId);
        Assert.DoesNotContain("CertificatePath", File.ReadAllText(_file), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Secure_mode_is_on_unless_the_admin_chose_to_stay_connected(bool? chosen, bool secure)
    {
        Assert.Equal(secure, new AppConfig { SecureMode = chosen }.IsSecure);
    }

    [Fact]
    public void A_certificate_thumbprint_is_saved_and_loaded_in_capitals()
    {
        new AppConfig { CertificateThumbprint = "edd475672106eb9c25820b0a0bd17ebb8b914876" }.Save(_file);

        var config = AppConfig.Load(_file);

        Assert.Equal("EDD475672106EB9C25820B0A0BD17EBB8B914876", config.CertificateThumbprint);
    }

    [Theory]
    [InlineData("\"EDD4756721\"")]
    [InlineData("\"EDD475672106EB9C25820B0A0BD17EBB8B91487Z\"")]
    [InlineData("42")]
    [InlineData("null")]
    public void A_thumbprint_that_is_not_40_hex_characters_is_ignored(string value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, "{\"TenantId\":\"t\",\"CertificateThumbprint\":" + value + "}");

        var config = AppConfig.Load(_file);

        Assert.Null(config.CertificateThumbprint);
        Assert.Equal("t", config.TenantId);
    }

    [Fact]
    public void The_file_keeps_its_key_names()
    {
        new AppConfig { TenantId = "t", ClientId = "c", Theme = "Light" }.Save(_file);

        var json = JsonNode.Parse(File.ReadAllText(_file))!.AsObject();

        Assert.Equal(new[] { "TenantId", "ClientId", "CertificateThumbprint", "Theme", "Products", "SecureMode" }, json.Select(p => p.Key));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Secure_mode_is_saved_and_loaded(bool secure)
    {
        new AppConfig { SecureMode = secure }.Save(_file);

        Assert.Equal(secure, AppConfig.Load(_file).SecureMode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"SecureMode":null}""")]
    [InlineData("""{"SecureMode":"yes"}""")]
    [InlineData("""{"SecureMode":1}""")]
    public void Secure_mode_not_chosen_or_not_a_boolean_is_asked_for_again(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, json);

        Assert.Null(AppConfig.Load(_file).SecureMode);
    }

    [Fact]
    public void Products_are_saved_and_only_known_ones_are_loaded()
    {
        Assert.Null(AppConfig.Load(_file).Products);

        new AppConfig { Products = new() { Products.Intune, "Not a product" } }.Save(_file);
        Assert.Equal(new[] { Products.Intune }, AppConfig.Load(_file).Products);

        new AppConfig { Products = new() }.Save(_file);
        Assert.Empty(AppConfig.Load(_file).Products!);

        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, """{"Products":[42,"Microsoft Intune",null]}""");
        Assert.Equal(new[] { Products.Intune }, AppConfig.Load(_file).Products);
    }

    [Theory]
    [InlineData("\"Light\"", "Light")]
    [InlineData("\"Dark\"", "Dark")]
    [InlineData("\"Purple\"", "System")]
    [InlineData("\"dark\"", "System")]
    [InlineData("42", "System")]
    [InlineData("null", "System")]
    public void Only_known_themes_are_accepted(string theme, string expected)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, $$$"""{"Theme": {{{theme}}}}""");

        Assert.Equal(expected, AppConfig.Load(_file).Theme);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("""{"TenantId": 42}""")]
    [InlineData("")]
    public void A_damaged_file_means_empty_settings(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, content);

        var config = AppConfig.Load(_file);

        Assert.Null(config.TenantId);
        Assert.Equal("System", config.Theme);
        // The file exists, so the app has run before: the welcome is not shown again.
        Assert.False(config.IsFirstRun);
    }

    [Fact]
    public void A_password_saved_by_an_earlier_version_is_removed_from_the_file()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, """{"TenantId":"contoso.onmicrosoft.com","ClientId":"c","CertificatePath":"p","CertificatePassword":"AQAAANCMnd8BFdER"}""");

        var config = AppConfig.Load(_file);

        Assert.Equal("contoso.onmicrosoft.com", config.TenantId);
        var text = File.ReadAllText(_file);
        Assert.DoesNotContain("CertificatePassword", text, StringComparison.Ordinal);
        Assert.DoesNotContain("AQAAANCMnd8BFdER", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CertificatePath", text, StringComparison.Ordinal);
        Assert.Equal("contoso.onmicrosoft.com", AppConfig.Load(_file).TenantId);
    }

    [Fact]
    public void A_settings_file_that_cannot_be_written_does_not_stop_the_app()
    {
        // A folder where the file should be makes the write fail.
        Directory.CreateDirectory(_file);

        var exception = Record.Exception(() => new AppConfig { TenantId = "t" }.Save(_file));

        Assert.Null(exception);
        Assert.Null(AppConfig.Load(_file).TenantId);
    }
}
