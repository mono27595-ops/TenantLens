using System;
using System.IO;
using System.Linq;
using TenantLens.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TenantLens.Services;
using Windows.Storage.Pickers;

namespace TenantLens.Views;

/// <summary>Edits the settings: Tenant ID, Client ID, the certificate file, secure mode, products and theme.</summary>
public sealed partial class SettingsDialog : ContentDialog
{
    private readonly AppConfig _config;
    private readonly IntPtr _window;
    private readonly ProductPicker _products;

    public SettingsDialog(AppConfig config, IntPtr window, XamlRoot root)
    {
        InitializeComponent();
        _config = config;
        _window = window;
        XamlRoot = root;

        TenantIdBox.Text = config.TenantId ?? string.Empty;
        ClientIdBox.Text = config.ClientId ?? string.Empty;
        CertificatePathBox.Text = config.CertificatePath ?? string.Empty;
        ThemeBox.SelectedItem = ThemeBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == config.Theme)
            ?? ThemeBox.Items[0];
        SecureModeSwitch.IsOn = config.SecureMode == true;
        _products = new ProductPicker(config.Products);
        ProductsHost.Content = _products.Panel;
    }

    /// <summary>True when Save changed the Tenant ID, Client ID or certificate, so an open connection no longer matches.</summary>
    public bool ConnectionChanged { get; private set; }

    /// <summary>True when Save turned secure mode on, so an open connection must end now.</summary>
    public bool SecureModeTurnedOn { get; private set; }

    /// <summary>True when Save changed the products, so the tabs and the permissions needed change too.</summary>
    public bool ProductsChanged { get; private set; }

    /// <summary>Lets the user choose a .pfx file. Returns its path, or null if they cancelled.</summary>
    public static async System.Threading.Tasks.Task<string?> PickCertificateAsync(IntPtr window)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".pfx");
        picker.FileTypeFilter.Add(".p12");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await PickCertificateAsync(_window) is { } path)
            {
                CertificatePathBox.Text = path;
                ErrorText.Text = string.Empty;
            }
        }
        catch (Exception ex)
        {
            // An unhandled error would close the app, so the picker's error is shown instead.
            ErrorText.Text = "Could not open the file picker: " + ex.Message;
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        CertificatePathBox.Text = string.Empty;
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
            path.Length > 0 && !File.Exists(path) ? "The certificate file no longer exists. Choose it again." :
            null;
        if (problem is not null)
        {
            ErrorText.Text = problem;
            args.Cancel = true;
            return;
        }

        var newPath = path.Length > 0 ? path : null;
        ConnectionChanged = tenant != (_config.TenantId ?? string.Empty)
            || client != (_config.ClientId ?? string.Empty)
            || newPath != _config.CertificatePath;

        _config.TenantId = tenant;
        _config.ClientId = client;
        _config.CertificatePath = newPath;
        _config.Theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "System";
        SecureModeTurnedOn = SecureModeSwitch.IsOn && _config.SecureMode != true;
        _config.SecureMode = SecureModeSwitch.IsOn;
        var products = _products.Selected;
        ProductsChanged = _config.Products is null || !products.OrderBy(p => p).SequenceEqual(_config.Products.OrderBy(p => p));
        _config.Products = products;
        _config.Save();
    }
}
