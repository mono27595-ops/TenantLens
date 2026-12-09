using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TenantLens.Models;
using TenantLens.Services;
using Windows.Graphics;
using Windows.Graphics.Display;
using Windows.Storage.Pickers;
using Windows.System;

namespace TenantLens;

public sealed partial class MainWindow : Window
{
    private readonly SortableResults<SearchResultItem> _results;
    private readonly SortableResults<IntuneAssignmentItem> _intuneResults;
    private readonly SortableResults<SharePointAccessItem> _sharePointResults;
    private readonly AppConfig _config = AppConfig.Load();
    private readonly AuthService _auth;
    private readonly AppOnlyAuthService _appAuth = new();
    private X509Certificate2? _certificate;
    private CancellationTokenSource? _sharePointScan;

    private const string Author = "Łukasz \"Mono\" Gryz";
    private const string RepositoryUrl = "https://github.com/mono27595-ops/TenantLens";

    private const int MinWidth = 560;
    private const int MaxWidth = 1400;
    private const int DefaultWidth = 1100;
    private const int DefaultHeight = 760;

    public MainWindow()
    {
        InitializeComponent();
        _auth = new AuthService(() => WindowHandle);

        var header = (Style)Application.Current.Resources["ColumnHeaderButtonStyle"];
        _results = new(EmailHeader, ResultsList, header,
            ("Type", r => r.ObjectType), ("Display Name", r => r.DisplayName), ("Account / UPN", r => r.Account), ("Matched As", r => r.MatchedProperty));
        _intuneResults = new(IntuneHeader, IntuneResultsList, header,
            ("Type", r => r.Category), ("Name", r => r.Name), ("Assignment", r => r.Assignment), ("Group ID", r => r.GroupId));
        _sharePointResults = new(SharePointHeader, SharePointResultsList, header,
            ("Type", r => r.Type), ("Site", r => r.Site), ("Location", r => r.Path), ("Access", r => r.Access), ("Through", r => r.Via));
        TitleLogo.Source = new BitmapImage(new Uri(AssetPath("Logo.png")));
        UpdateEmptyState();
        ConfigureWindow();
    }

    private IntPtr WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    /// <summary>Files in Assets sit next to the app, or in the folder a single-file app unpacks itself to.</summary>
    private static string AssetPath(string file) => Path.Combine(AppContext.BaseDirectory, "Assets", file);

    private void ConfigureWindow()
    {
        try
        {
            var appWindow = AppWindow;

            var titleBar = appWindow.TitleBar;
            titleBar.ExtendsContentIntoTitleBar = true;
            // Tall (48 px) minimize, maximize and close buttons, centred like the Settings and About icons.
            titleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            SetTitleBar(TitleBarArea);
            appWindow.SetIcon(AssetPath("TenantLens.ico"));
            RootGrid.Loaded += (_, _) =>
            {
                UpdateCaptionInset();
                RootGrid.XamlRoot.Changed += (_, _) => UpdateCaptionInset();
            };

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

    /// <summary>Keeps the title bar buttons clear of the window's minimize, maximize and close buttons.</summary>
    private void UpdateCaptionInset()
    {
        var scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
        var inset = AppWindow.TitleBar.RightInset / scale;
        if (inset > 0)
        {
            CaptionButtonsColumn.Width = new GridLength(inset);
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidSizeChange)
        {
            UpdateCaptionInset();
        }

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
        var email = EmailBox.Text = InputText.Clean(EmailBox.Text);
        if (email.Length == 0)
        {
            SetStatus("Enter an email address to search.");
            return;
        }
        if (!InputText.IsAddress(email))
        {
            SetStatus("Enter a valid email address, such as jane.doe@contoso.com.");
            return;
        }

        if (await GetConnectionAsync(StatusText) is not (string tenant, string client))
        {
            return;
        }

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
            EmailEmptyTitle.Text = "No results found";
            EmailEmptyDetail.Text = $"No user or group uses '{email}' as a primary address or alias.";
            UpdateEmptyState();
            SetStatus(found.Count == 0 ? string.Empty : $"Found {found.Count} object(s) with '{email}' as an address or alias.");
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

    /// <summary>The saved Tenant ID and Client ID, after opening Settings if either is missing.</summary>
    private async Task<(string Tenant, string Client)?> GetConnectionAsync(TextBlock status)
    {
        if (string.IsNullOrWhiteSpace(_config.TenantId) || string.IsNullOrWhiteSpace(_config.ClientId))
        {
            await ShowSettingsAsync();
        }
        if (string.IsNullOrWhiteSpace(_config.TenantId) || string.IsNullOrWhiteSpace(_config.ClientId))
        {
            status.Text = "Open Settings and fill in Tenant ID and Client ID first.";
            return null;
        }

        // Values saved by earlier versions may still have spaces copied along with them.
        return (InputText.Clean(_config.TenantId), InputText.Clean(_config.ClientId));
    }

    private async void SettingsButton_Click(object sender, RoutedEventArgs e) => await ShowSettingsAsync();

    private async Task ShowSettingsAsync()
    {
        var dialog = new SettingsDialog(_config, WindowHandle, Content.XamlRoot);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            _certificate = dialog.Certificate;
        }
    }

    private async void EmailExportButton_Click(object sender, RoutedEventArgs e) =>
        await ExportAsync(_results, "Email search", StatusText, ("Object ID", r => r.ObjectId));

    private async void IntuneExportButton_Click(object sender, RoutedEventArgs e) =>
        await ExportAsync(_intuneResults, "Intune assignments", IntuneStatusText, ("Group name", r => r.GroupName));

    private async void SharePointExportButton_Click(object sender, RoutedEventArgs e) =>
        await ExportAsync(_sharePointResults, "SharePoint access", SharePointStatusText, ("URL", r => r.Url));

    /// <summary>Saves the results, in their current order, to an Excel file the user chooses.</summary>
    private async Task ExportAsync<T>(SortableResults<T> results, string name, TextBlock status, params (string Title, Func<T, string> Value)[] extra)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = $"Tenant Lens - {name} - {DateTime.Now:yyyy-MM-dd HHmm}"
        };
        picker.FileTypeChoices.Add("Excel workbook", new List<string> { ".xlsx" });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        if (await picker.PickSaveFileAsync() is not { } file)
        {
            return;
        }

        try
        {
            var (headers, rows) = results.ToTable(extra);
            await Task.Run(() => XlsxWriter.Write(file.Path, name, headers, rows));
            status.Text = $"Exported {rows.Count:N0} row(s) to {file.Path}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            status.Text = "Export failed: " + ex.Message;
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
        EmailExportButton.IsEnabled = _results.Count > 0;
    }

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        EmailPanel.Visibility = sender.SelectedItem == EmailTab ? Visibility.Visible : Visibility.Collapsed;
        IntunePanel.Visibility = sender.SelectedItem == IntuneTab ? Visibility.Visible : Visibility.Collapsed;
        SharePointPanel.Visibility = sender.SelectedItem == SharePointTab ? Visibility.Visible : Visibility.Collapsed;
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

        var groupName = GroupBox.Text = InputText.Clean(GroupBox.Text);
        if (groupName.Length == 0)
        {
            IntuneStatusText.Text = "Enter a group name or object ID to search.";
            return;
        }
        if (!InputText.IsGroupName(groupName))
        {
            IntuneStatusText.Text = $"Group names have at most {InputText.MaxGroupNameLength} characters.";
            return;
        }

        if (await GetConnectionAsync(IntuneStatusText) is not (string tenant, string client))
        {
            return;
        }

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
            IntuneStatusText.Text = InputText.IsObjectId(groupName, out _)
                ? $"No group with the ID '{groupName}' was found."
                : $"No group named '{groupName}' was found.";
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
        if (result.NameDiffers)
        {
            status += $" Its name in Entra ID is written differently from '{groupName}' (spaces, dashes or letter case).";
        }
        if (result.Groups.Count > 1)
        {
            status += $" {result.Groups.Count} groups share this name; compare the Group ID column.";
        }

        IntuneStatusText.Text = result.Items.Count == 0 ? string.Empty : status;
        UpdateIntuneEmptyState("No assignments found", (result.Failures.Count == 0
            ? "Nothing in the searched Intune areas is assigned directly to this group."
            : "Some areas could not be read, so assignments may exist there.")
            + (result.NameDiffers ? $" The group's name in Entra ID is '{result.Groups[0].DisplayName}'." : string.Empty));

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
        IntuneExportButton.IsEnabled = _intuneResults.Count > 0;
    }

    private async void AboutButton_Click(object sender, RoutedEventArgs e)
    {
        var version = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(MainWindow).Assembly.GetName().Version?.ToString(3)
            ?? "unknown";
        var secondary = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new Image
        {
            Source = new BitmapImage(new Uri(AssetPath("Logo.png"))),
            Width = 64,
            Height = 64,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 12)
        });
        panel.Children.Add(new TextBlock { Text = "Version " + version, FontSize = 14 });
        panel.Children.Add(new TextBlock { Text = "Made by " + Author, FontSize = 14 });
        panel.Children.Add(new HyperlinkButton
        {
            Content = RepositoryUrl.Replace("https://", string.Empty),
            NavigateUri = new Uri(RepositoryUrl),
            Padding = new Thickness(0),
            Margin = new Thickness(0, 8, 0, 8)
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Free and open source under the MIT License. Tenant Lens only reads data from your tenant.",
            FontSize = 12,
            Foreground = secondary,
            TextWrapping = TextWrapping.Wrap
        });

        var dialog = new ContentDialog
        {
            Title = "Tenant Lens",
            Content = panel,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot
        };
        await dialog.ShowAsync();
    }

    private async void SharePointSearchButton_Click(object sender, RoutedEventArgs e) => await RunSharePointSearchAsync();

    private async void SharePointUserBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && _sharePointScan is null)
        {
            await RunSharePointSearchAsync();
        }
    }

    private async Task RunSharePointSearchAsync()
    {
        // While a search runs, the button stops it.
        if (_sharePointScan is not null)
        {
            _sharePointScan.Cancel();
            SharePointSearchButton.IsEnabled = false;
            SharePointStatusText.Text = "Stopping...";
            return;
        }

        var person = SharePointUserBox.Text = InputText.Clean(SharePointUserBox.Text);
        if (person.Length == 0 || !InputText.IsAddress(person) && !InputText.IsObjectId(person, out _))
        {
            SharePointStatusText.Text = person.Length == 0
                ? "Enter the person's email address, UPN or object ID."
                : "Enter a valid email address or UPN, or an object ID such as 00000000-0000-0000-0000-000000000000.";
            return;
        }
        if (await GetConnectionAsync(SharePointStatusText) is not (string tenant, string client))
        {
            return;
        }
        if (GetCertificate() is not { } certificate)
        {
            return;
        }

        _sharePointResults.Clear();
        SharePointWarning.IsOpen = false;
        UpdateSharePointEmptyState("Searching...", "Results appear here as they are found. This can take a long time in a large tenant.");
        SharePointProgress.IsActive = true;
        SharePointSearchButton.Content = "Stop";
        SharePointStatusText.Text = "Signing in and finding the person...";
        using var scan = _sharePointScan = new CancellationTokenSource();
        try
        {
            _auth.Configure(client, tenant);
            _appAuth.Configure(client, tenant, certificate);
            var service = new SharePointAccessService(() => _auth.GetAccessTokenAsync(), _appAuth.GetTokenAsync);

            var found = new Progress<SharePointAccessItem>(item =>
            {
                _sharePointResults.Add(item);
                UpdateSharePointEmptyState(null, null);
            });
            var progress = new Progress<SharePointScanProgress>(p =>
            {
                // Updates can arrive after the search has ended; they must not replace the final message.
                if (ReferenceEquals(_sharePointScan, scan) && !scan.IsCancellationRequested)
                {
                    SharePointStatusText.Text = $"Checked {p.SitesDone:N0} of {p.SitesTotal:N0} sites and {p.ItemsChecked:N0} items...";
                }
            });

            var result = await service.SearchAsync(person, IncludeOneDriveBox.IsChecked == true, IncludeInheritedBox.IsChecked == true, found, progress, scan.Token);
            ShowSharePointResult(person, result);
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested)
        {
            SharePointStatusText.Text = "Stopped before the person's groups were read.";
            UpdateSharePointEmptyState("Stopped", "Search again to start over.");
        }
        catch (Exception ex)
        {
            SharePointStatusText.Text = "Search failed: " + ex.Message;
            UpdateSharePointEmptyState("Search failed", "See the message above.");
        }
        finally
        {
            _sharePointScan = null;
            SharePointProgress.IsActive = false;
            SharePointSearchButton.Content = "Search";
            SharePointSearchButton.IsEnabled = true;
        }
    }

    /// <summary>The certificate from Settings, loaded once per launch, or null with the reason shown.</summary>
    private X509Certificate2? GetCertificate()
    {
        if (_certificate is not null)
        {
            return _certificate;
        }
        if (string.IsNullOrEmpty(_config.CertificatePath))
        {
            SharePointStatusText.Text = "This tab needs the app's certificate. Choose its .pfx file in Settings.";
            return null;
        }

        try
        {
            return _certificate = AppOnlyAuthService.LoadCertificate(_config.CertificatePath, _config.CertificatePassword);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            SharePointStatusText.Text = "The certificate could not be opened: " + ex.Message.Trim() + " Check the file and password in Settings.";
            return null;
        }
    }

    private void ShowSharePointResult(string person, SharePointScanResult result)
    {
        if (result.User is null)
        {
            SharePointStatusText.Text = $"No user found with '{person}' as UPN, email address or alias.";
            UpdateSharePointEmptyState("Person not found", "Check the address. Use the UPN if the email address is not found.");
            return;
        }

        var scope = $"{result.SitesDone:N0} of {result.SitesTotal:N0} sites and {result.ItemsChecked:N0} items checked";
        SharePointStatusText.Text = result.Found == 0 ? string.Empty : result.Stopped
            ? $"Stopped. Found {result.Found:N0} place(s) {result.User.DisplayName} can access ({scope}). Double-click a result to open it."
            : $"Found {result.Found:N0} place(s) {result.User.DisplayName} can access ({scope}). Double-click a result to open it.";
        UpdateSharePointEmptyState(
            result.Stopped ? "Stopped" : "No access found",
            result.Stopped ? "Nothing was found before the search was stopped." : "This person has no access of their own to the sites that were checked.");

        if (result.Failures.Count > 0)
        {
            const int Shown = 100;
            SharePointWarning.Title = $"Results may be incomplete: {result.Failures.Count:N0} place(s) could not be read";
            SharePointWarningText.Text = string.Join(Environment.NewLine, result.Failures.Take(Shown))
                + (result.Failures.Count > Shown ? $"{Environment.NewLine}...and {result.Failures.Count - Shown:N0} more." : string.Empty);
            SharePointWarning.IsOpen = true;
        }
    }

    private void UpdateSharePointEmptyState(string? title, string? detail)
    {
        if (title is not null)
        {
            SharePointEmptyTitle.Text = title;
        }
        if (detail is not null)
        {
            SharePointEmptyDetail.Text = detail;
        }

        SharePointEmptyPanel.Visibility = _sharePointResults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SharePointResultsList.Visibility = _sharePointResults.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SharePointExportButton.IsEnabled = _sharePointResults.Count > 0;
    }

    private async void SharePointResultsList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Only open web addresses, never other kinds of links a server might return.
        if ((e.OriginalSource as FrameworkElement)?.DataContext is SharePointAccessItem item
            && Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            await Launcher.LaunchUriAsync(uri);
        }
    }
}
