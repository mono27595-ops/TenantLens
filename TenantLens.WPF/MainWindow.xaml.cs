using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using TenantLens.Models;
using TenantLens.Services;
using Wpf.Ui.Controls;

namespace TenantLens;

public partial class MainWindow : FluentWindow
{
    private readonly ObservableCollection<SearchResultItem> _results = new();
    private readonly AppConfig _config = AppConfig.Load();
    private readonly AuthService _auth;

    public MainWindow()
    {
        InitializeComponent();
        _auth = new AuthService(() => new System.Windows.Interop.WindowInteropHelper(this).Handle);
        ResultsList.ItemsSource = _results;
        TenantIdBox.Text = _config.TenantId ?? string.Empty;
        ClientIdBox.Text = _config.ClientId ?? string.Empty;
        UpdateEmptyState();
    }

    private async void SearchButton_Click(object sender, RoutedEventArgs e) => await RunSearchAsync();

    private void EmailBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _ = RunSearchAsync();
        }
    }

    private async Task RunSearchAsync()
    {
        var email = (EmailBox.Text ?? string.Empty).Trim();
        if (email.Length == 0)
        {
            SetStatus("Enter an email address to search.");
            return;
        }
        if (!email.Contains("@"))
        {
            SetStatus("That doesn't look like an email address.");
            return;
        }

        var tenant = (TenantIdBox.Text ?? string.Empty).Trim();
        var client = (ClientIdBox.Text ?? string.Empty).Trim();
        if (tenant.Length == 0 || client.Length == 0)
        {
            SetStatus("Fill in Tenant ID and Client ID first.");
            return;
        }

        _config.TenantId = tenant;
        _config.ClientId = client;
        _config.Save();

        SetBusy(true, "Authenticating and searching tenant...");
        try
        {
            _auth.Configure(client, tenant);
            var service = new GraphSearchService(_auth);
            var found = await service.SearchAsync(email);
            _results.Clear();
            foreach (var item in found)
            {
                _results.Add(item);
            }
            UpdateEmptyState();
            SetStatus(
                found.Count == 0
                    ? $"No objects found with '{email}' as an address or alias."
                    : $"Found {found.Count} object(s) with '{email}' as an address or alias.");
        }
        catch (Exception ex)
        {
            SetStatus("Search failed: " + ex.Message);
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    private void SetBusy(bool busy, string? message)
    {
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SearchButton.IsEnabled = !busy;
        if (message is not null)
        {
            SetStatus(message);
        }
    }

    private void SetStatus(string message) => StatusText.Text = message;

    private void UpdateEmptyState()
    {
        EmptyResultsText.Visibility = _results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultsList.Visibility = _results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
