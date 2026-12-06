using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TenantLens.Models;
using TenantLens.Services;
using Windows.Graphics;
using Windows.Graphics.Display;
using Windows.System;

namespace TenantLens;

public sealed partial class MainWindow : Window
{
    private readonly ObservableCollection<SearchResultItem> _results = new();
    private readonly ObservableCollection<IntuneAssignmentItem> _intuneResults = new();
    private readonly AppConfig _config = AppConfig.Load();
    private readonly AuthService _auth;

    private const int MinWidth = 560;
    private const int MaxWidth = 1400;
    private const int DefaultWidth = 1100;
    private const int DefaultHeight = 740;

    public MainWindow()
    {
        InitializeComponent();
        _auth = new AuthService(() => WinRT.Interop.WindowNative.GetWindowHandle(this));
        ResultsList.ItemsSource = _results;
        IntuneResultsList.ItemsSource = _intuneResults;
        TenantIdBox.Text = _config.TenantId ?? string.Empty;
        ClientIdBox.Text = _config.ClientId ?? string.Empty;
        UpdateEmptyState();
        ConfigureWindow();
    }

    private void ConfigureWindow()
    {
        try
        {
            var appWindow = AppWindow;

            var titleBar = appWindow.TitleBar;
            titleBar.ExtendsContentIntoTitleBar = true;
            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            SetTitleBar(TitleBarArea);

            appWindow.Resize(new SizeInt32 { Width = DefaultWidth, Height = DefaultHeight });

            var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
            var work = area.WorkArea;
            appWindow.Move(new PointInt32
            {
                X = work.X + (work.Width - DefaultWidth) / 2,
                Y = work.Y + (work.Height - DefaultHeight) / 2
            });

            appWindow.Changed += OnAppWindowChanged;
        }
        catch
        {
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        var size = sender.Size;
        if (size.Width == 0)
        {
            return;
        }

        var clamped = Math.Clamp(size.Width, MinWidth, MaxWidth);
        if (clamped != size.Width)
        {
            sender.Resize(new SizeInt32 { Width = clamped, Height = size.Height });
        }
    }

    private async void SearchButton_Click(object sender, RoutedEventArgs e) => await RunSearchAsync();

    private async void EmailBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            await RunSearchAsync();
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
        Progress.IsActive = busy;
        SearchButton.IsEnabled = !busy;
        if (message is not null)
        {
            SetStatus(message);
        }
    }

    private void SetStatus(string message) => StatusText.Text = message;

    private void UpdateEmptyState()
    {
        EmptyResultsPanel.Visibility = _results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultsList.Visibility = _results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var intune = sender.SelectedItem == IntuneTab;
        EmailPanel.Visibility = intune ? Visibility.Collapsed : Visibility.Visible;
        IntunePanel.Visibility = intune ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void IntuneSearchButton_Click(object sender, RoutedEventArgs e) => await RunIntuneSearchAsync();

    private async void GroupBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            await RunIntuneSearchAsync();
        }
    }

    private async Task RunIntuneSearchAsync()
    {
        if (!IntuneSearchButton.IsEnabled)
        {
            return;
        }

        var groupName = GroupBox.Text.Trim();
        if (groupName.Length == 0)
        {
            IntuneStatusText.Text = "Enter a security group name to search.";
            return;
        }

        var tenant = TenantIdBox.Text.Trim();
        var client = ClientIdBox.Text.Trim();
        if (tenant.Length == 0 || client.Length == 0)
        {
            IntuneStatusText.Text = "Fill in Tenant ID and Client ID first.";
            return;
        }

        _config.TenantId = tenant;
        _config.ClientId = client;
        _config.Save();

        _intuneResults.Clear();
        IntuneWarning.IsOpen = false;
        UpdateIntuneEmptyState("Searching...", "Checking apps, policies, scripts and profiles.");
        IntuneSearchButton.IsEnabled = false;
        IntuneProgress.IsActive = true;
        IntuneStatusText.Text = "Authenticating and searching Intune...";
        try
        {
            _auth.Configure(client, tenant);
            var service = new IntuneAssignmentService(() => _auth.GetAccessTokenAsync(IntuneAssignmentService.Scopes));
            ShowIntuneResult(groupName, await service.SearchAsync(groupName));
        }
        catch (Exception ex)
        {
            IntuneStatusText.Text = "Search failed: " + ex.Message;
            UpdateIntuneEmptyState("Search failed", "See the message above.");
        }
        finally
        {
            IntuneProgress.IsActive = false;
            IntuneSearchButton.IsEnabled = true;
        }
    }

    private void ShowIntuneResult(string groupName, IntuneSearchResult result)
    {
        if (result.Groups.Count == 0)
        {
            IntuneStatusText.Text = $"No group named '{groupName}' was found.";
            UpdateIntuneEmptyState("Group not found", result.Suggestions.Count == 0
                ? "Check the spelling. The full group name is needed."
                : "Did you mean: " + string.Join(", ", result.Suggestions) + "?");
            return;
        }

        foreach (var item in result.Items)
        {
            _intuneResults.Add(item);
        }

        var status = $"Found {result.Items.Count} Intune assignment(s) for '{result.Groups[0].DisplayName}'.";
        if (result.Groups.Count > 1)
        {
            status += $" {result.Groups.Count} groups share this name; compare the Group ID column.";
        }

        IntuneStatusText.Text = status;
        UpdateIntuneEmptyState("No assignments found", result.Failures.Count == 0
            ? "Nothing in the searched Intune areas is assigned directly to this group."
            : "Some areas could not be read, so assignments may exist there.");

        if (result.Failures.Count > 0)
        {
            IntuneWarning.Title = $"Results may be incomplete: {result.Failures.Count} area(s) could not be read";
            IntuneWarningText.Text = string.Join(Environment.NewLine, result.Failures);
            IntuneWarning.IsOpen = true;
        }
    }

    private void UpdateIntuneEmptyState(string title, string detail)
    {
        IntuneEmptyTitle.Text = title;
        IntuneEmptyDetail.Text = detail;
        IntuneEmptyPanel.Visibility = _intuneResults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        IntuneResultsList.Visibility = _intuneResults.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
