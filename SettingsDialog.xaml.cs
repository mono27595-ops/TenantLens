using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TenantLens.Services;
using Windows.Storage.Pickers;

namespace TenantLens;

/// <summary>Edits the connection settings: Tenant ID, Client ID and the SharePoint tab's certificate file.</summary>
public sealed partial class SettingsDialog : ContentDialog
{
    private readonly AppConfig _config;
    private readonly IntPtr _window;

    public SettingsDialog(AppConfig config, IntPtr window, XamlRoot root)
    {
        InitializeComponent();
        _config = config;
        _window = window;
        XamlRoot = root;

        TenantIdBox.Text = config.TenantId ?? string.Empty;
        ClientIdBox.Text = config.ClientId ?? string.Empty;
        CertificatePathBox.Text = config.CertificatePath ?? string.Empty;
        PasswordBox.Password = config.CertificatePassword;
    }

    /// <summary>The certificate checked on save, or null if none is set.</summary>
    public X509Certificate2? Certificate { get; private set; }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".pfx");
        picker.FileTypeFilter.Add(".p12");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _window);
        if (await picker.PickSingleFileAsync() is { } file)
        {
            CertificatePathBox.Text = file.Path;
            ErrorText.Text = string.Empty;
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        CertificatePathBox.Text = string.Empty;
        PasswordBox.Password = string.Empty;
        ErrorText.Text = string.Empty;
    }

    private void OnSave(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // Spaces and invisible characters copied along with the IDs are removed, and shown removed.
        var tenant = TenantIdBox.Text = InputText.Clean(TenantIdBox.Text);
        var client = ClientIdBox.Text = InputText.Clean(ClientIdBox.Text);
        var path = InputText.Clean(CertificatePathBox.Text);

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

        if (path.Length > 0)
        {
            // Check the file and password now, rather than at the first SharePoint search.
            try
            {
                Certificate = LoadWithPassword(path);
                if (Certificate.NotAfter < DateTime.Now)
                {
                    throw new CryptographicException($"The certificate expired on {Certificate.NotAfter:yyyy-MM-dd}.");
                }
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
            {
                Certificate = null;
                ErrorText.Text = "The certificate could not be opened: " + ex.Message.Trim() + " Check the file and the password.";
                args.Cancel = true;
                return;
            }
        }

        _config.TenantId = tenant;
        _config.ClientId = client;
        _config.CertificatePath = path.Length > 0 ? path : null;
        _config.CertificatePassword = path.Length > 0 ? PasswordBox.Password : string.Empty;
        _config.Save();
    }

    /// <summary>
    /// Opens the certificate with the password as typed. If that fails and the password has spaces at the start
    /// or end, as when it was copied, it tries again without them and keeps the one that worked.
    /// </summary>
    private X509Certificate2 LoadWithPassword(string path)
    {
        try
        {
            return AppOnlyAuthService.LoadCertificate(path, PasswordBox.Password);
        }
        catch (CryptographicException) when (InputText.Clean(PasswordBox.Password) != PasswordBox.Password)
        {
            var certificate = AppOnlyAuthService.LoadCertificate(path, InputText.Clean(PasswordBox.Password));
            PasswordBox.Password = InputText.Clean(PasswordBox.Password);
            return certificate;
        }
    }
}
