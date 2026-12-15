using System;
using System.Linq;
using System.Security.Cryptography;
using TenantLens.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TenantLens.Services;

namespace TenantLens.Views;

/// <summary>Edits the settings: Tenant ID, Client ID, the certificate, secure mode, products and theme.</summary>
public sealed partial class SettingsDialog : ContentDialog
{
    private readonly AppConfig _config;
    private readonly ProductPicker _products;

    public SettingsDialog(AppConfig config, XamlRoot root)
    {
        InitializeComponent();
        _config = config;
        XamlRoot = root;

        TenantIdBox.Text = config.TenantId ?? string.Empty;
        ClientIdBox.Text = config.ClientId ?? string.Empty;
        FillStoreCertificates(config.CertificateThumbprint);
        ThemeBox.SelectedItem = ThemeBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == config.Theme)
            ?? ThemeBox.Items[0];
        SecureModeSwitch.IsOn = config.IsSecure;
        _products = new ProductPicker(config.Products);
        ProductsHost.Content = _products.Panel;
    }

    /// <summary>True when Save changed the Tenant ID, Client ID or certificate, so an open connection no longer matches.</summary>
    public bool ConnectionChanged { get; private set; }

    /// <summary>True when Save changed secure mode, so the Connect button appears or goes, and an open connection may end.</summary>
    public bool SecureModeChanged { get; private set; }

    /// <summary>True when Save changed the products, so the tabs and the permissions needed change too.</summary>
    public bool ProductsChanged { get; private set; }

    /// <summary>
    /// Lists the certificates of the Windows store whose key is in the TPM or kept by Windows Hello. A saved certificate that is gone stays listed as
    /// missing, so saving does not drop it silently.
    /// </summary>
    private void FillStoreCertificates(string? saved)
    {
        try
        {
            foreach (var certificate in AppOnlyAuthService.ListStoreCertificates())
            {
                StoreCertificateBox.Items.Add(new ComboBoxItem { Content = certificate.Label, Tag = certificate.Thumbprint });
            }
        }
        catch (Exception ex) when (ex is CryptographicException or UnauthorizedAccessException)
        {
            ErrorText.Text = "Could not read the Windows certificate store: " + ex.Message;
        }

        if (StoreCertificateBox.Items.Count == 0 && ErrorText.Text.Length == 0)
        {
            ErrorText.Text = "No certificate with its key in the TPM or protected by Windows Hello was found. The setup guide shows how to create one in the TPM.";
        }

        if (saved is not null && !StoreCertificateBox.Items.OfType<ComboBoxItem>().Any(i => (string)i.Tag == saved))
        {
            StoreCertificateBox.Items.Add(new ComboBoxItem { Content = $"Missing, expired or unprotected certificate ({saved})", Tag = saved });
        }

        StoreCertificateBox.SelectedItem = StoreCertificateBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == saved);
    }

    private void OnSave(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // Spaces and invisible characters copied along with the IDs are removed, and shown removed.
        var tenant = TenantIdBox.Text = InputText.Clean(TenantIdBox.Text);
        var client = ClientIdBox.Text = InputText.Clean(ClientIdBox.Text);
        var thumbprint = (StoreCertificateBox.SelectedItem as ComboBoxItem)?.Tag as string;

        // Both are part of the sign-in address, so only well-formed values are accepted.
        var problem =
            tenant.Length > 0 && !InputText.IsTenantId(tenant) ? "The Tenant ID must be a GUID or a domain such as contoso.onmicrosoft.com." :
            client.Length > 0 && !InputText.IsObjectId(client, out client) ? "The Client ID must be a GUID, such as 00000000-0000-0000-0000-000000000000." :
            null;
        if (problem is not null)
        {
            ErrorText.Text = problem;
            args.Cancel = true;
            return;
        }

        ConnectionChanged = tenant != (_config.TenantId ?? string.Empty)
            || client != (_config.ClientId ?? string.Empty)
            || thumbprint != _config.CertificateThumbprint;

        _config.TenantId = tenant;
        _config.ClientId = client;
        _config.CertificateThumbprint = thumbprint;
        _config.Theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "System";
        SecureModeChanged = SecureModeSwitch.IsOn != _config.IsSecure;
        _config.SecureMode = SecureModeSwitch.IsOn;
        var products = _products.Selected;
        ProductsChanged = _config.Products is null || !products.OrderBy(p => p).SequenceEqual(_config.Products.OrderBy(p => p));
        _config.Products = products;
        _config.Save();
    }
}
