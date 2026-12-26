using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TenantLens.Controls;
using TenantLens.Models;
using TenantLens.Services;
using Windows.Graphics;
using Windows.Graphics.Display;
using Windows.Security.Credentials.UI;
using Windows.Storage.Pickers;
using Windows.System;

namespace TenantLens.Views;

public sealed partial class MainWindow : Window
{
    private readonly SortableResults<SearchResultItem> _results;
    private readonly SortableResults<IntuneAssignmentItem> _intuneResults;
    private readonly SortableResults<SharePointAccessItem> _sharePointResults;
    private readonly SortableResults<SharePointFolderItem> _storageResults;
    private readonly SortableResults<CleanupItem> _cleanupResults;
    private readonly SortableResults<RequestItem> _requestResults;
    private readonly SortableResults<HealthCheckItem> _healthResults;
    private readonly SortableResults<HealthCheckItem> _userCheckResults;

    // The full results; the tables show all of them, or only the issues when "Only issues" is checked.
    private List<HealthCheckItem> _healthItems = new();
    private List<HealthCheckItem> _userCheckItems = new();
    private List<RequestItem> _requestItems = new();
    private readonly List<CheckBox> _healthAreaBoxes = new();
    private readonly CheckBox _healthAllAreasBox = new() { Content = "All areas" };
    private readonly AppConfig _config = AppConfig.Load();
    private readonly AppOnlyAuthService _appAuth = new();
    private CancellationTokenSource? _sharePointScan;
    private CancellationTokenSource? _storageScan;
    private Task<string?>? _connection;
    private int _queries;
    private RectInt32 _titleBarPassthrough;

    private const string Author = "Łukasz \"Mono\" Gryz";
    private const string RepositoryUrl = "https://github.com/mono27595-ops/TenantLens";
    private const string SetupGuideUrl = RepositoryUrl + "/blob/master/docs/entra-setup.md";

    private const int MinWidth = 560;
    private const int DefaultWidth = 1100;
    private const int DefaultHeight = 760;

    public MainWindow()
    {
        InitializeComponent();

        var header = (Style)Application.Current.Resources["ColumnHeaderButtonStyle"];
        _results = new(EmailHeader, ResultsList, header,
            ("Type", r => r.ObjectType), ("Display Name", r => r.DisplayName), ("Account / UPN", r => r.Account), ("Matched As", r => r.MatchedProperty));
        _intuneResults = new(IntuneHeader, IntuneResultsList, header,
            ("Type", r => r.Category), ("Name", r => r.Name), ("Object ID", r => r.ObjectId), ("Assignment", r => r.Assignment));
        _sharePointResults = new(SharePointHeader, SharePointResultsList, header,
            ("Type", r => r.Type), ("Site", r => r.Site), ("Location", r => r.Path), ("Access", r => r.Access), ("Through", r => r.Via));
        _results.EnableHorizontalScroll(EmailTableScroll, EmailTable);
        _intuneResults.EnableHorizontalScroll(IntuneTableScroll, IntuneTable);
        _sharePointResults.EnableHorizontalScroll(SharePointTableScroll, SharePointTable);
        _storageResults = new(StorageHeader, StorageResultsList, header,
            ("Location", r => r.Location), ("Size", r => r.Size), ("Folder", r => r.Name));
        _storageResults.SortByNumber("Size", r => r.Bytes);
        _storageResults.EnableHorizontalScroll(StorageTableScroll, StorageTable);
        _cleanupResults = new(CleanupHeader, CleanupResultsList, header,
            ("Type", r => r.Type), ("Name", r => r.Name), ("Details", r => r.Details), ("Last activity", r => r.LastActivity),
            ("Created", r => r.Created), ("Reason", r => r.Reason), ("Status", r => r.Status), ("Object ID", r => r.ObjectId));
        _cleanupResults.EnableHorizontalScroll(CleanupTableScroll, CleanupTable);
        _requestResults = new(RequestsHeader, RequestsResultsList, header,
            ("Type", r => r.Type), ("Requested by", r => r.RequestedBy), ("Request", r => r.Subject), ("Requested", r => r.Requested),
            ("Status", r => r.Status), ("Details", r => r.Details));
        _requestResults.EnableHorizontalScroll(RequestsTableScroll, RequestsTable);
        _healthResults = new(HealthHeader, HealthResultsList, header,
            ("Area", r => r.Area), ("Check", r => r.Check), ("Result", r => r.Result), ("Details", r => r.Details));
        _healthResults.EnableHorizontalScroll(HealthTableScroll, HealthTable);
        BuildHealthAreas();
        _userCheckResults = new(UserCheckHeader, UserCheckResultsList, header,
            ("Source", r => r.Area), ("Check", r => r.Check), ("Result", r => r.Result), ("Details", r => r.Details));
        _userCheckResults.EnableHorizontalScroll(UserCheckTableScroll, UserCheckTable);
        TitleLogo.Source = new BitmapImage(new Uri(AssetPath("Logo.png")));
        UpdateEmptyState();
        ConfigureWindow();
        RootGrid.ActualThemeChanged += (_, _) => UpdateCaptionButtonColors();
        ApplyTheme();
        UpdateConnectState();
        if (_config.IsFirstRun || _config.Products is null || _config.SecureMode is null)
        {
            RootGrid.Loaded += OnFirstLoaded;
        }
    }

    /// <summary>
    /// The first start welcomes the user; then, until products are chosen (also after an update from a version without
    /// them), it asks which products the tenant uses and lists the permissions they need.
    /// </summary>
    private async void OnFirstLoaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= OnFirstLoaded;
        try
        {
            var openSettings = _config.IsFirstRun && await ShowWelcomeAsync();
            if (_config.Products is null)
            {
                await ChooseProductsAsync();
            }
            if (_config.SecureMode is null)
            {
                await ChooseSecureModeAsync();
            }
            if (openSettings)
            {
                await ShowSettingsAsync();
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "The start-up questions could not be shown: " + ex.Message;
        }
    }

    /// <summary>
    /// On the first start, points to the setup guide: the app cannot connect until the tenant has an app
    /// registration with a certificate. Saving the settings file afterwards keeps it from showing again.
    /// Returns true when the user chose to open Settings.
    /// </summary>
    private async Task<bool> ShowWelcomeAsync()
    {
        var panel = new StackPanel { Spacing = 8, MaxWidth = 460 };
        panel.Children.Add(new TextBlock
        {
            Text = "Before Tenant Lens can connect, your tenant needs an app registration in Entra ID with a "
                + "certificate and read-only application permissions. The setup guide shows each step and "
                + "which permissions each tab needs.",
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(new HyperlinkButton
        {
            Content = "Open the setup guide",
            NavigateUri = new Uri(SetupGuideUrl),
            Padding = new Thickness(0),
            Margin = new Thickness(0, 4, 0, 4)
        });
        panel.Children.Add(new TextBlock
        {
            Text = "When the app registration is ready, enter its IDs and choose its certificate in Settings. "
                + "The guide is also linked in About.",
            TextWrapping = TextWrapping.Wrap
        });

        var dialog = new ContentDialog
        {
            Title = "Welcome to Tenant Lens",
            Content = panel,
            PrimaryButtonText = "Open Settings",
            CloseButtonText = "Later",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        var result = await dialog.ShowAsync();
        _config.Save();
        return result == ContentDialogResult.Primary;
    }

    /// <summary>Asks which products the tenant uses, saves the answer, and shows the permissions they need.</summary>
    private async Task ChooseProductsAsync()
    {
        var picker = new ProductPicker(_config.Products);
        var dialog = new ContentDialog
        {
            Title = "Which products does your tenant use?",
            Content = new ScrollViewer { Content = picker.Panel, MaxHeight = 480, Padding = new Thickness(0, 0, 12, 0) },
            PrimaryButtonText = "Continue",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        await dialog.ShowAsync();
        _config.Products = picker.Selected;
        _config.Save();
        ApplyProducts();
        await ShowPermissionsAsync();
    }

    /// <summary>Asks whether to stay connected or to connect for each query (secure mode), and saves the answer.</summary>
    private async Task ChooseSecureModeAsync()
    {
        var secure = new RadioButton
        {
            Content = new TextBlock
            {
                Text = "Secure mode (recommended): connect when a query starts and disconnect when it finishes, so no sign-in or token is kept between queries. There is no Connect button.",
                TextWrapping = TextWrapping.Wrap
            },
            IsChecked = true
        };
        var stay = new RadioButton
        {
            Content = new TextBlock
            {
                Text = "Stay connected: connect once, and stay connected until you disconnect or close the app.",
                TextWrapping = TextWrapping.Wrap
            }
        };
        AutomationProperties.SetName(stay, "Stay connected");
        AutomationProperties.SetName(secure, "Secure mode");
        var panel = new StackPanel { Spacing = 12, MaxWidth = 460 };
        panel.Children.Add(new TextBlock
        {
            Text = "Choose how long a connection lasts; you can change it later in Settings.",
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["SecondaryTextStyle"]
        });
        panel.Children.Add(secure);
        panel.Children.Add(stay);

        var dialog = new ContentDialog
        {
            Title = "How should Tenant Lens connect?",
            Content = panel,
            PrimaryButtonText = "Continue",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        await dialog.ShowAsync();
        _config.SecureMode = secure.IsChecked == true;
        _config.Save();
        UpdateConnectState();
    }

    /// <summary>Lists the permissions the chosen products need, with a button that copies the list.</summary>
    private async Task ShowPermissionsAsync()
    {
        var products = _config.Products ?? new List<string>();
        var panel = new StackPanel { Spacing = 12, MaxWidth = 680 };
        panel.Children.Add(new TextBlock
        {
            Text = "Add these as application permissions to the app registration, then grant admin consent. They are all read-only.",
            TextWrapping = TextWrapping.Wrap
        });

        // One card per API under its heading, like the result tables; each permission is a row: the name, then why.
        var list = new StackPanel { Spacing = 24 };
        foreach (var api in Products.PermissionsFor(products).GroupBy(p => p.Api))
        {
            var section = new StackPanel { Spacing = 8 };
            section.Children.Add(new TextBlock { Text = $"{api.Key} ({api.Count()})", FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var rows = new StackPanel { Spacing = 10 };
            section.Children.Add(new Border { Style = (Style)Application.Current.Resources["CardStyle"], Child = rows });
            foreach (var permission in api)
            {
                var row = new Grid { ColumnSpacing = 16 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new TextBlock
                {
                    Text = permission.Name,
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    IsTextSelectionEnabled = true,
                    TextWrapping = TextWrapping.Wrap
                });
                var reason = new TextBlock
                {
                    Text = permission.Reason,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Style = (Style)Application.Current.Resources["SecondaryTextStyle"]
                };
                Grid.SetColumn(reason, 1);
                row.Children.Add(reason);
                rows.Children.Add(row);
            }
            list.Children.Add(section);
        }
        panel.Children.Add(new ScrollViewer { MaxHeight = 400, Content = list, Padding = new Thickness(0, 0, 12, 0) });
        if (products.Contains(Products.Exchange))
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Exchange Online: message trace also needs a one-time step in the tenant. See \"Message trace\" in the setup guide.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Style = (Style)Application.Current.Resources["SecondaryTextStyle"]
            });
        }

        var dialog = new ContentDialog
        {
            Title = $"Permissions to grant ({Products.PermissionsFor(products).Count})",
            Content = panel,
            PrimaryButtonText = "Copy list",
            CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        // Wider than a standard dialog, so permission names fit on one line.
        dialog.Resources["ContentDialogMaxWidth"] = 760.0;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            // Copies and stays open, so the user can still read the list.
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(Products.PermissionsText(products));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            dialog.PrimaryButtonText = "Copied";
            args.Cancel = true;
        };
        await dialog.ShowAsync();
    }

    /// <summary>Hides the tabs, options and tenant check areas of products the tenant does not use.</summary>
    private void ApplyProducts()
    {
        var used = _config.Products;
        bool Uses(string product) => used is null || used.Contains(product);

        IntuneTab.Visibility = Uses(Products.Intune) ? Visibility.Visible : Visibility.Collapsed;
        SharePointTab.Visibility = Uses(Products.SharePoint) ? Visibility.Visible : Visibility.Collapsed;
        StorageTab.Visibility = Uses(Products.SharePoint) ? Visibility.Visible : Visibility.Collapsed;
        if (Tabs.SelectedItem is SelectorBarItem { Visibility: Visibility.Collapsed })
        {
            Tabs.SelectedItem = EmailTab;
        }

        // Inactive users need sign-in dates (Entra ID P1); Intune devices need Intune.
        InactiveUsersBox.Visibility = Uses(Products.EntraP1) ? Visibility.Visible : Visibility.Collapsed;
        InactiveUsersBox.IsChecked = InactiveUsersBox.IsChecked == true && Uses(Products.EntraP1);
        IntuneDevicesBox.Visibility = Uses(Products.Intune) ? Visibility.Visible : Visibility.Collapsed;
        IntuneDevicesBox.IsChecked = IntuneDevicesBox.IsChecked == true && Uses(Products.Intune);

        // Reported emails need Exchange Online; access packages need Entra ID P2 (entitlement management).
        ReportedEmailsBox.Visibility = Uses(Products.Exchange) ? Visibility.Visible : Visibility.Collapsed;
        ReportedEmailsBox.IsChecked = ReportedEmailsBox.IsChecked == true && Uses(Products.Exchange);
        AccessPackagesBox.Visibility = Uses(Products.EntraP2) ? Visibility.Visible : Visibility.Collapsed;
        AccessPackagesBox.IsChecked = AccessPackagesBox.IsChecked == true && Uses(Products.EntraP2);

        RebuildHealthAreas();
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
            TitleBarButtons.LayoutUpdated += (_, _) => UpdateTitleBarPassthrough();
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
            // Only the window's title bar, size and position depend on this; the app still works without them.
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

    /// <summary>
    /// Tells Windows that the Connect, Settings and About buttons take clicks. With the content extended into the
    /// title bar, Windows can otherwise treat that strip as the part that drags the window, and a click on a
    /// button then does nothing. Runs after every layout, because the buttons move when the window or the
    /// Connect button's text changes size.
    /// </summary>
    private void UpdateTitleBarPassthrough()
    {
        if (TitleBarButtons.XamlRoot is not { } root || TitleBarButtons.ActualWidth == 0)
        {
            return;
        }

        var scale = root.RasterizationScale;
        var bounds = TitleBarButtons.TransformToVisual(null).TransformBounds(
            new Windows.Foundation.Rect(0, 0, TitleBarButtons.ActualWidth, TitleBarButtons.ActualHeight));
        var rect = new RectInt32(
            (int)Math.Round(bounds.X * scale),
            (int)Math.Round(bounds.Y * scale),
            (int)Math.Round(bounds.Width * scale),
            (int)Math.Round(bounds.Height * scale));
        if (rect.Equals(_titleBarPassthrough))
        {
            return;
        }

        _titleBarPassthrough = rect;
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, new[] { rect });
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

        // Narrower than this, the search box and buttons no longer fit.
        if (size.Width < MinWidth)
        {
            sender.Resize(new SizeInt32 { Width = MinWidth, Height = size.Height });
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
        // Enter in the box also starts a search, so a search that is running or connecting is not started twice.
        if (!SearchButton.IsEnabled)
        {
            return;
        }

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

        if (!await EnsureConnectedAsync(StatusText, SearchButton))
        {
            return;
        }
        QueryStarted();

        SetBusy(true, "Searching tenant...");
        try
        {
            var service = new GraphSearchService(GraphTokenAsync);
            var found = await service.SearchAsync(email, CancellationToken.None);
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
            QueryEnded();
        }
    }

    private Task<string> GraphTokenAsync() => _appAuth.GetTokenAsync(AppOnlyAuthService.GraphResource, CancellationToken.None);

    /// <summary>
    /// True when connected, after connecting if needed. Otherwise shows why in the status line. The tab's button is
    /// off while connecting, so a second click cannot start the same query twice once the connection is made.
    /// </summary>
    private async Task<bool> EnsureConnectedAsync(TextBlock status, Control button)
    {
        if (_appAuth.IsConnected)
        {
            return true;
        }

        string? error;
        var wasEnabled = button.IsEnabled;
        button.IsEnabled = false;
        try
        {
            // In secure mode the Connect button is hidden, so the tab's status line shows the connection starting.
            status.Text = "Connecting...";
            error = await ConnectAsync();
        }
        catch (Exception ex)
        {
            // A dialog failed. The tabs call this before their own try, so it is caught here.
            error = "Could not connect: " + ex.Message;
        }
        finally
        {
            button.IsEnabled = wasEnabled;
        }

        if (!_appAuth.IsConnected)
        {
            status.Text = error ?? "Could not connect to the tenant.";
        }

        return _appAuth.IsConnected;
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_appAuth.IsConnected)
        {
            try
            {
                if (await ConnectAsync() is { } error)
                {
                    SetStatus(error);
                }
            }
            catch (Exception ex)
            {
                // A dialog failed. An unhandled error would close the app.
                SetStatus("Could not connect: " + ex.Message);
            }
            return;
        }

        var flyout = new MenuFlyout();
        var disconnect = new MenuFlyoutItem { Text = "Disconnect", Icon = new FontIcon { Glyph = "\uE8CD" } };
        disconnect.Click += (_, _) => Disconnect();
        flyout.Items.Add(disconnect);
        MenuTheme.Apply(flyout, RootGrid);
        flyout.ShowAt(ConnectButton);
    }

    /// <summary>
    /// Connects, or joins the connection already being made: a query started while another one connects, for example
    /// during a Windows Hello prompt, waits for that connection instead of failing.
    /// Returns a message for the status line when it could not connect, or null.
    /// </summary>
    private Task<string?> ConnectAsync() =>
        _connection is { IsCompleted: false } running ? running : _connection = ConnectOnceAsync();

    /// <summary>
    /// Connects with the saved certificate from the Windows store, or one the user chooses now. No password is asked
    /// for: Windows signs with the key in the TPM, or after the user's Windows Hello gesture.
    /// </summary>
    private async Task<string?> ConnectOnceAsync()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_config.TenantId) || string.IsNullOrWhiteSpace(_config.ClientId))
            {
                await AskForIdsAsync();
            }
            if (string.IsNullOrWhiteSpace(_config.TenantId) || string.IsNullOrWhiteSpace(_config.ClientId))
            {
                return "Enter the Tenant ID and Client ID of the app registration to connect.";
            }

            // Values saved by earlier versions may still have spaces copied along with them.
            var tenant = InputText.Clean(_config.TenantId);
            var client = InputText.Clean(_config.ClientId);

            if (_config.CertificateThumbprint is null && !await ChooseCertificateAsync())
            {
                return "Choose the app's certificate from the Windows certificate store to connect.";
            }

            SetConnectState("Connecting...", "\uE895", enabled: false);
            return await ConnectFromStoreAsync(tenant, client, _config.CertificateThumbprint!);
        }
        finally
        {
            UpdateConnectState();
        }
    }

    /// <summary>
    /// Asks which certificate of the Windows store to connect with. Saves the choice and returns true, or false when
    /// there is none or the user cancelled.
    /// </summary>
    private async Task<bool> ChooseCertificateAsync()
    {
        IReadOnlyList<StoreCertificate> found;
        string? storeError = null;
        try
        {
            found = AppOnlyAuthService.ListStoreCertificates();
        }
        catch (Exception ex) when (ex is CryptographicException or UnauthorizedAccessException)
        {
            found = Array.Empty<StoreCertificate>();
            storeError = "Could not read the Windows certificate store: " + ex.Message.Trim();
        }

        var list = new ComboBox { Header = "Certificate in the Windows store", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var certificate in found)
        {
            list.Items.Add(new ComboBoxItem { Content = certificate.Label, Tag = certificate.Thumbprint });
        }
        list.SelectedIndex = found.Count > 0 ? 0 : -1;

        var panel = new StackPanel { Spacing = 12, MaxWidth = 520 };
        panel.Children.Add(new TextBlock
        {
            Text = "Tenant Lens connects with the certificate of its app registration in Entra ID, from your Windows "
                + "certificate store. Its key is in this PC's TPM, so it cannot be copied off the PC, or kept by Windows Hello, "
                + "which asks for your PIN, face or fingerprint. No password is needed.\n\n"
                + "To change it later, go to Settings.",
            TextWrapping = TextWrapping.Wrap
        });
        if (found.Count > 0)
        {
            panel.Children.Add(list);
        }
        else
        {
            panel.Children.Add(new TextBlock
            {
                Text = storeError ?? "Your Windows certificate store has no certificate with its key in the TPM or protected by Windows Hello. The setup guide shows how to get one; then connect again.",
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["ErrorTextStyle"]
            });
            panel.Children.Add(new HyperlinkButton
            {
                Content = "Open the setup guide",
                NavigateUri = new Uri(SetupGuideUrl),
                Padding = new Thickness(0)
            });
        }

        var dialog = new ContentDialog
        {
            Title = "Choose the certificate",
            Content = panel,
            PrimaryButtonText = "Use this certificate",
            IsPrimaryButtonEnabled = found.Count > 0,
            CloseButtonText = "Cancel",
            DefaultButton = found.Count > 0 ? ContentDialogButton.Primary : ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && (list.SelectedItem as ComboBoxItem)?.Tag is string thumbprint)
        {
            _config.CertificateThumbprint = thumbprint;
            _config.Save();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Connects with a certificate from the Windows store. No password is asked for: Tenant Lens asks for Windows Hello
    /// before it signs in with a TPM key, and Windows asks for it by itself before it uses a Windows Hello key.
    /// Returns a message for the status line on failure.
    /// </summary>
    private async Task<string?> ConnectFromStoreAsync(string tenant, string client, string thumbprint)
    {
        try
        {
            // Opening the certificate reads it from the store and checks it, without using its key.
            var certificate = AppOnlyAuthService.LoadFromStore(thumbprint);
            if (AppOnlyAuthService.ProtectionOf(certificate) == KeyProtection.Tpm
                && await VerifyWithWindowsHelloAsync() is { } refused)
            {
                certificate.Dispose();
                return refused;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            await _appAuth.ConnectAsync(client, tenant, certificate, timeout.Token);
            return null;
        }
        catch (Exception ex)
        {
            // Any error goes to the status line: an exception here would close the app.
            return ex is CryptographicException or UnauthorizedAccessException
                ? "The certificate could not be used: " + ex.Message.Trim()
                : "Connecting failed: " + ex.Message.Trim();
        }
    }

    /// <summary>
    /// Asks the user to confirm with Windows Hello (PIN, face or fingerprint) before Tenant Lens signs in with a TPM key,
    /// which Windows would otherwise use without asking. Returns null when confirmed, or why it was not: without
    /// Windows Hello, Tenant Lens does not connect.
    /// </summary>
    private async Task<string?> VerifyWithWindowsHelloAsync()
    {
        var available = await UserConsentVerifier.CheckAvailabilityAsync();
        if (available != UserConsentVerifierAvailability.Available)
        {
            return WindowsHelloProblem(available.ToString());
        }

        // The prompt belongs to this window, so it opens in front of Tenant Lens.
        var result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(
            WindowHandle, "Confirm it's you to connect Tenant Lens to the tenant.");
        return result == UserConsentVerificationResult.Verified ? null : WindowsHelloProblem(result.ToString());
    }

    /// <summary>The status line message for a Windows Hello check that did not confirm the user.</summary>
    private static string WindowsHelloProblem(string reason) => reason switch
    {
        nameof(UserConsentVerificationResult.Canceled) => "Windows Hello was cancelled, so Tenant Lens did not connect. Run the query again to retry.",
        nameof(UserConsentVerificationResult.NotConfiguredForUser) =>
            "Tenant Lens connects only after Windows Hello confirms it's you. Set up a PIN, face or fingerprint in Settings > Accounts > Sign-in options.",
        nameof(UserConsentVerificationResult.DeviceNotPresent) =>
            "Tenant Lens connects only after Windows Hello confirms it's you, and no Windows Hello device was found.",
        nameof(UserConsentVerificationResult.DisabledByPolicy) =>
            "Tenant Lens connects only after Windows Hello confirms it's you, and Windows Hello is turned off by your organization's policy.",
        nameof(UserConsentVerificationResult.DeviceBusy) => "Windows Hello is busy. Try again in a moment.",
        nameof(UserConsentVerificationResult.RetriesExhausted) => "Windows Hello could not confirm it's you after several tries, so Tenant Lens did not connect.",
        _ => $"Windows Hello did not confirm it's you ({reason}), so Tenant Lens did not connect."
    };

    /// <summary>
    /// Asks for the Tenant ID and Client ID of the app registration, says where to find them, and saves them.
    /// Keeps the dialog open until both are valid or the user cancels.
    /// </summary>
    private async Task AskForIdsAsync()
    {
        var tenantBox = new TextBox
        {
            Header = "Tenant ID",
            PlaceholderText = "Directory (tenant) ID, or a domain such as contoso.onmicrosoft.com",
            MaxLength = 300,
            Text = _config.TenantId ?? string.Empty
        };
        var clientBox = new TextBox
        {
            Header = "Client ID",
            PlaceholderText = "Application (client) ID",
            MaxLength = 100,
            Text = _config.ClientId ?? string.Empty
        };
        var error = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["ErrorTextStyle"]
        };
        var panel = new StackPanel { Spacing = 12, MinWidth = 400 };
        panel.Children.Add(new TextBlock
        {
            Text = "Tenant Lens connects through its app registration in Entra ID. Enter its two IDs, from the app "
                + "registration's Overview page in the Entra admin center (App registrations > Tenant Lens).\n\n"
                + "They are saved, and can be changed later in Settings.",
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(tenantBox);
        panel.Children.Add(clientBox);
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            Title = "Enter the app registration's IDs",
            Content = panel,
            PrimaryButtonText = "Next",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            // Spaces and invisible characters copied along with the IDs are removed, and shown removed.
            var tenant = tenantBox.Text = InputText.Clean(tenantBox.Text);
            var client = clientBox.Text = InputText.Clean(clientBox.Text);

            // Both are part of the sign-in address, so only well-formed values are accepted.
            error.Text =
                !InputText.IsTenantId(tenant) ? "The Tenant ID must be a GUID or a domain such as contoso.onmicrosoft.com." :
                !InputText.IsObjectId(client, out client) ? "The Client ID must be a GUID, such as 00000000-0000-0000-0000-000000000000." :
                string.Empty;
            if (error.Text.Length > 0)
            {
                args.Cancel = true;
                return;
            }

            _config.TenantId = tenant;
            _config.ClientId = client;
            _config.Save();
        };

        await dialog.ShowAsync();
    }

    /// <summary>A query has connected and started; it must call QueryEnded when it finishes, however it ends.</summary>
    private void QueryStarted() => _queries++;

    /// <summary>
    /// In secure mode the connection lasts one query: when the last running query ends, the sign-in and the opened
    /// certificate are forgotten, so the next query connects again.
    /// </summary>
    private void QueryEnded()
    {
        _queries--;
        if (_queries == 0 && _config.IsSecure && _appAuth.IsConnected)
        {
            Disconnect();
        }
    }

    /// <summary>Stops a running scan and forgets the sign-in and the certificate.</summary>
    private void Disconnect()
    {
        _sharePointScan?.Cancel();
        _storageScan?.Cancel();
        _appAuth.Disconnect();
        UpdateConnectState();
    }

    /// <summary>
    /// Shows the connection on the Connect button. In secure mode every query connects by itself and disconnects when
    /// it finishes, so the button is hidden.
    /// </summary>
    private void UpdateConnectState()
    {
        ConnectButton.Visibility = _config.IsSecure ? Visibility.Collapsed : Visibility.Visible;
        if (_appAuth.IsConnected)
        {
            SetConnectState("Connected", "\uE73E", enabled: true);
            ToolTipService.SetToolTip(ConnectButton, $"Connected to {_config.TenantId}. Select to disconnect.");
        }
        else
        {
            SetConnectState("Connect", "\uE71B", enabled: true);
            ToolTipService.SetToolTip(ConnectButton, "Connect to the tenant with the app's certificate");
        }
    }

    private void SetConnectState(string text, string glyph, bool enabled)
    {
        ConnectText.Text = text;
        ConnectIcon.Glyph = glyph;
        ConnectButton.IsEnabled = enabled;
        AutomationProperties.SetName(ConnectButton, text);
    }

    private async void SettingsButton_Click(object sender, RoutedEventArgs e) => await ShowSettingsAsync();

    private async Task ShowSettingsAsync()
    {
        var dialog = new SettingsDialog(_config, Content.XamlRoot) { RequestedTheme = RootGrid.RequestedTheme };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        ApplyTheme();
        if (dialog.ProductsChanged)
        {
            ApplyProducts();
            await ShowPermissionsAsync();
        }
        if ((dialog.ConnectionChanged || _config.IsSecure && dialog.SecureModeChanged && _queries == 0) && _appAuth.IsConnected)
        {
            // Either the connection was made with the old tenant, app or certificate, or secure mode now ends it.
            Disconnect();
        }
        UpdateConnectState();
    }

    /// <summary>Applies the theme chosen in Settings: Light, Dark, or the Windows setting (System).</summary>
    private void ApplyTheme()
    {
        RootGrid.RequestedTheme = _config.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        UpdateCaptionButtonColors();
    }

    /// <summary>
    /// The minimize, maximize and close buttons are drawn by Windows in its own theme, so their colors are set to
    /// match the app's theme when the two differ.
    /// </summary>
    private void UpdateCaptionButtonColors()
    {
        try
        {
            var titleBar = AppWindow.TitleBar;
            var dark = RootGrid.ActualTheme == ElementTheme.Dark;
            var fore = dark ? Colors.White : Colors.Black;
            var shade = dark ? (byte)255 : (byte)0;
            titleBar.ButtonForegroundColor = fore;
            titleBar.ButtonHoverForegroundColor = fore;
            titleBar.ButtonPressedForegroundColor = fore;
            titleBar.ButtonInactiveForegroundColor = dark ? Windows.UI.Color.FromArgb(255, 150, 150, 150) : Windows.UI.Color.FromArgb(255, 140, 140, 140);
            titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(24, shade, shade, shade);
            titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(40, shade, shade, shade);
        }
        catch
        {
            // Only the look of the title bar buttons depends on this.
        }
    }

    private async void EmailExportButton_Click(object sender, RoutedEventArgs e) =>
        await ExportAsync(_results, "Email hunt", StatusText, ("Object ID", r => r.ObjectId));

    private async void IntuneExportButton_Click(object sender, RoutedEventArgs e) =>
        await ExportAsync(_intuneResults, "Intune assignments", IntuneStatusText, ("Group name", r => r.GroupName));

    private async void SharePointExportButton_Click(object sender, RoutedEventArgs e) =>
        await ExportAsync(_sharePointResults, "SharePoint access", SharePointStatusText, ("URL", r => r.Url));

    private async void StorageExportButton_Click(object sender, RoutedEventArgs e) =>
        await ExportAsync(_storageResults, "SharePoint storage", StorageStatusText, ("Size in bytes", r => r.Bytes.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("URL", r => r.Url));

    private async void UserCheckExportButton_Click(object sender, RoutedEventArgs e) =>
        await ExportAsync(_userCheckResults, "User checker", UserCheckStatusText, ("Needs", r => r.Needs));

    private async void HealthExportButton_Click(object sender, RoutedEventArgs e) =>
        await ExportAsync(_healthResults, "Tenant check", HealthStatusText, ("Needs", r => r.Needs));

    private async void CleanupExportButton_Click(object sender, RoutedEventArgs e) =>
        await ExportAsync(_cleanupResults, "Cleanup report", CleanupStatusText);

    private async void RequestsExportButton_Click(object sender, RoutedEventArgs e) =>
        await ExportAsync(_requestResults, "User requests", RequestsStatusText);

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
            await Task.Run(() => XlsxWriter.Write(file.Path, name, headers, rows), CancellationToken.None);
            status.Text = $"Exported {rows.Count:N0} row(s) to {file.Path}. The file holds tenant data: store and share it with care.";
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
        StoragePanel.Visibility = sender.SelectedItem == StorageTab ? Visibility.Visible : Visibility.Collapsed;
        CleanupPanel.Visibility = sender.SelectedItem == CleanupTab ? Visibility.Visible : Visibility.Collapsed;
        RequestsPanel.Visibility = sender.SelectedItem == RequestsTab ? Visibility.Visible : Visibility.Collapsed;
        HealthPanel.Visibility = sender.SelectedItem == HealthTab ? Visibility.Visible : Visibility.Collapsed;
        UserCheckPanel.Visibility = sender.SelectedItem == UserCheckTab ? Visibility.Visible : Visibility.Collapsed;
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

        if (!await EnsureConnectedAsync(IntuneStatusText, IntuneSearchButton))
        {
            return;
        }
        QueryStarted();

        _intuneResults.Clear();
        IntuneWarning.IsOpen = false;
        UpdateIntuneEmptyState("Searching...", "Checking apps, policies, scripts and profiles.");
        IntuneSearchButton.IsEnabled = false;
        IntuneProgress.IsActive = true;
        IntuneStatusText.Text = "Searching Intune...";
        try
        {
            var service = new IntuneAssignmentService(GraphTokenAsync);
            ShowIntuneResult(groupName, await service.SearchAsync(groupName, CancellationToken.None));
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
            QueryEnded();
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
            status += $" {result.Groups.Count} groups share this name; the results include all of them.";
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

    private async void CleanupSearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CleanupSearchButton.IsEnabled)
        {
            return;
        }

        var options = new CleanupOptions(
            InactiveUsersBox.IsChecked == true, EntraDevicesBox.IsChecked == true,
            IntuneDevicesBox.IsChecked == true, EmptyGroupsBox.IsChecked == true);
        if (!(options.InactiveUsers || options.EntraDevices || options.IntuneDevices || options.EmptyGroups))
        {
            CleanupStatusText.Text = "Choose at least one thing to look for.";
            return;
        }

        if (!await EnsureConnectedAsync(CleanupStatusText, CleanupSearchButton))
        {
            return;
        }
        QueryStarted();

        _cleanupResults.Clear();
        CleanupWarning.IsOpen = false;
        UpdateCleanupEmptyState("Searching...", "Reading users, devices and groups. In a large tenant this can take a few minutes.");
        CleanupSearchButton.IsEnabled = false;
        CleanupProgress.IsActive = true;
        CleanupStatusText.Text = "Searching...";
        try
        {
            var service = new CleanupService(GraphTokenAsync);
            ShowCleanupResult(await service.SearchAsync(options, DateTimeOffset.UtcNow, CancellationToken.None));
        }
        catch (Exception ex)
        {
            CleanupStatusText.Text = "Search failed: " + ex.Message;
            UpdateCleanupEmptyState("Search failed", "See the message below.");
        }
        finally
        {
            CleanupProgress.IsActive = false;
            CleanupSearchButton.IsEnabled = true;
            QueryEnded();
        }
    }

    private void ShowCleanupResult(CleanupResult result)
    {
        foreach (var item in result.Items)
        {
            _cleanupResults.Add(item);
        }

        // "3 users, 1 Entra device": product names keep their capital letter.
        var counts = result.Items.GroupBy(i => i.Type).Select(g =>
            $"{g.Count():N0} {(g.Key is "User" or "Guest" or "Group" ? g.Key.ToLowerInvariant() : g.Key)}{(g.Count() == 1 ? string.Empty : "s")}");
        CleanupStatusText.Text = result.Items.Count == 0
            ? string.Empty
            : $"Found {result.Items.Count:N0} cleanup candidate(s): {string.Join(", ", counts)}. Check each one before removing it.";
        UpdateCleanupEmptyState("Nothing to clean up", result.Failures.Count == 0
            ? "No inactive users or devices, and no empty groups, were found."
            : "Some areas could not be read, so candidates may exist there.");

        if (result.Failures.Count > 0)
        {
            CleanupWarning.Title = $"Results may be incomplete: {result.Failures.Count} area(s) could not be read";
            CleanupWarningText.Text = string.Join(Environment.NewLine, result.Failures);
            CleanupWarning.IsOpen = true;
        }
    }

    private async void RequestsSearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (!RequestsSearchButton.IsEnabled)
        {
            return;
        }

        var options = new RequestOptions(AppConsentBox.IsChecked == true, ReportedEmailsBox.IsChecked == true, AccessPackagesBox.IsChecked == true);
        if (!(options.AppConsent || options.ReportedEmails || options.AccessPackages))
        {
            RequestsStatusText.Text = "Choose at least one kind of request.";
            return;
        }

        if (!await EnsureConnectedAsync(RequestsStatusText, RequestsSearchButton))
        {
            return;
        }
        QueryStarted();

        _requestItems = new();
        _requestResults.Clear();
        RequestsWarning.IsOpen = false;
        UpdateRequestsEmptyState("Searching...", "Reading the requests users made.");
        RequestsSearchButton.IsEnabled = false;
        RequestsProgress.IsActive = true;
        RequestsStatusText.Text = "Searching...";
        try
        {
            var result = await new RequestsService(GraphTokenAsync).SearchAsync(options, DateTimeOffset.UtcNow, CancellationToken.None);
            _requestItems = result.Items;
            ShowRequests();

            var pending = result.Items.Count(i => i.IsPending);
            var counts = result.Items.GroupBy(i => i.Type).Select(g => $"{g.Count():N0} {g.Key.ToLowerInvariant()}");
            RequestsStatusText.Text = result.Items.Count == 0
                ? string.Empty
                : $"Found {result.Items.Count:N0} request(s), {pending:N0} pending: {string.Join(", ", counts)}. Answer them in the admin centers.";
            if (result.Failures.Count > 0)
            {
                RequestsWarning.Title = $"Results may be incomplete: {result.Failures.Count} source(s) could not be read";
                RequestsWarningText.Text = string.Join(Environment.NewLine, result.Failures);
                RequestsWarning.IsOpen = true;
            }
        }
        catch (Exception ex)
        {
            RequestsStatusText.Text = "Search failed: " + ex.Message;
            UpdateRequestsEmptyState("Search failed", "See the message below.");
        }
        finally
        {
            RequestsProgress.IsActive = false;
            RequestsSearchButton.IsEnabled = true;
            QueryEnded();
        }
    }

    private void RequestsOnlyPendingBox_Click(object sender, RoutedEventArgs e)
    {
        if (_requestItems.Count > 0)
        {
            ShowRequests();
        }
    }

    /// <summary>Shows every request, or only the pending ones when "Only pending" is checked.</summary>
    private void ShowRequests()
    {
        _requestResults.Clear();
        foreach (var item in _requestItems.Where(i => RequestsOnlyPendingBox.IsChecked != true || i.IsPending))
        {
            _requestResults.Add(item);
        }

        UpdateRequestsEmptyState(
            _requestItems.Count == 0 ? "No requests" : "Nothing pending",
            _requestItems.Count == 0
                ? "No user made a request in the last 30 days, and none is pending."
                : "Every request has been answered. Clear \"Only pending\" to see them.");
    }

    private void UpdateRequestsEmptyState(string title, string detail)
    {
        RequestsEmptyTitle.Text = title;
        RequestsEmptyDetail.Text = detail;
        RequestsEmptyPanel.Visibility = _requestResults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RequestsResultsList.Visibility = _requestResults.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RequestsExportButton.IsEnabled = _requestResults.Count > 0;
    }

    private void UpdateCleanupEmptyState(string title, string detail)
    {
        CleanupEmptyTitle.Text = title;
        CleanupEmptyDetail.Text = detail;
        CleanupEmptyPanel.Visibility = _cleanupResults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CleanupResultsList.Visibility = _cleanupResults.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CleanupExportButton.IsEnabled = _cleanupResults.Count > 0;
    }

    /// <summary>One checkbox per tenant check area, made from the service's list so the two always match.</summary>
    private void BuildHealthAreas()
    {
        _healthAllAreasBox.Click += (_, _) =>
        {
            var on = _healthAllAreasBox.IsChecked == true;
            foreach (var box in _healthAreaBoxes)
            {
                box.IsChecked = on;
            }
            UpdateHealthAreas();
        };
        ApplyProducts();
    }

    /// <summary>The area options, only for areas that have checks for the products the tenant uses.</summary>
    private void RebuildHealthAreas()
    {
        HealthAreasPanel.Children.Clear();
        _healthAreaBoxes.Clear();
        HealthAreasPanel.Children.Add(_healthAllAreasBox);
        foreach (var area in NewHealthService().AreasFor(_config.Products))
        {
            var box = new CheckBox { Content = area, IsChecked = true, Margin = new Thickness(24, 0, 0, 0) };
            box.Click += (_, _) => UpdateHealthAreas();
            _healthAreaBoxes.Add(box);
            HealthAreasPanel.Children.Add(box);
        }

        UpdateHealthAreas();
    }

    private HealthCheckService NewHealthService() => new(_appAuth.GetTokenAsync) { UsedProducts = _config.Products };

    private List<string> ChosenHealthAreas() =>
        _healthAreaBoxes.Where(b => b.IsChecked == true).Select(b => (string)b.Content).ToList();

    private void UpdateHealthAreas()
    {
        var chosen = ChosenHealthAreas().Count;
        // Partly checked when some areas are chosen, as in File Explorer's "select all".
        _healthAllAreasBox.IsChecked = chosen == _healthAreaBoxes.Count ? true : chosen == 0 ? false : null;
        HealthAreasButton.Content = chosen == _healthAreaBoxes.Count ? "All areas" : $"{chosen} of {_healthAreaBoxes.Count} areas";
    }

    private void HealthAreasFlyout_Opening(object sender, object e) => MenuTheme.Apply(HealthAreasFlyout, RootGrid);

    private async void HealthRunButton_Click(object sender, RoutedEventArgs e)
    {
        var areas = ChosenHealthAreas();
        if (areas.Count == 0)
        {
            HealthStatusText.Text = "Choose at least one area to check.";
            return;
        }
        if (!HealthRunButton.IsEnabled || !await EnsureConnectedAsync(HealthStatusText, HealthRunButton))
        {
            return;
        }
        QueryStarted();

        _healthResults.Clear();
        _healthItems = new();
        UpdateHealthEmptyState("Checking...", "Reading settings across the tenant. In a large tenant this can take a few minutes.");
        HealthRunButton.IsEnabled = false;
        HealthProgress.IsActive = true;
        try
        {
            var service = NewHealthService();
            var total = service.CheckCount(areas);
            HealthStatusText.Text = $"Checked 0 of {total}...";
            // Updates are posted to the window and can arrive after the run has ended; they must not replace the summary.
            var finished = false;
            var progress = new Progress<int>(done =>
            {
                if (!finished)
                {
                    HealthStatusText.Text = $"Checked {done} of {total}...";
                }
            });
            var results = await service.RunAsync(DateTimeOffset.UtcNow, progress, CancellationToken.None, areas);
            finished = true;
            _healthItems = results;
            ShowResults(_healthResults, _healthItems, HealthOnlyIssuesBox);

            // Recommendations are listed under their check, so they are counted apart from the checks.
            int Of(string result) => results.Count(r => r.Result == result && !r.IsRecommendation);
            var recommendations = results.Count(r => r.IsRecommendation);
            var listed = recommendations > 0 ? $" {recommendations} open recommendation(s) listed." : string.Empty;
            HealthStatusText.Text = $"{Of("Pass")} passed, {Of("Issue")} with issues, {Of("n/a")} n/a.{listed} Hover over a result to see the permission it needs.";
            UpdateHealthEmptyState("No issues", "Every check passed or is n/a. Clear \"Only issues\" to see them.");
        }
        catch (Exception ex)
        {
            HealthStatusText.Text = "Tenant check failed: " + ex.Message;
            UpdateHealthEmptyState("Tenant check failed", "See the message below.");
        }
        finally
        {
            HealthProgress.IsActive = false;
            HealthRunButton.IsEnabled = true;
            QueryEnded();
        }
    }

    private void UpdateHealthEmptyState(string title, string detail)
    {
        HealthEmptyTitle.Text = title;
        HealthEmptyDetail.Text = detail;
        HealthEmptyPanel.Visibility = _healthResults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HealthResultsList.Visibility = _healthResults.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HealthExportButton.IsEnabled = _healthResults.Count > 0;
    }

    private async void UserCheckButton_Click(object sender, RoutedEventArgs e) => await RunUserCheckAsync();

    private async void UserCheckBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            await RunUserCheckAsync();
        }
    }

    private async Task RunUserCheckAsync()
    {
        if (!UserCheckButton.IsEnabled)
        {
            return;
        }

        var person = UserCheckBox.Text = InputText.Clean(UserCheckBox.Text);
        if (person.Length == 0)
        {
            UserCheckStatusText.Text = "Enter a person's email address, UPN or object ID.";
            return;
        }
        if (!InputText.IsAddress(person) && !InputText.IsObjectId(person, out _))
        {
            UserCheckStatusText.Text = "Enter a valid email address, UPN or object ID, such as jane.doe@contoso.com.";
            return;
        }
        if (!await EnsureConnectedAsync(UserCheckStatusText, UserCheckButton))
        {
            return;
        }
        QueryStarted();

        _userCheckResults.Clear();
        _userCheckItems = new();
        UpdateUserCheckEmptyState("Checking...", "Reading the account, its sign-ins and its devices.");
        UserCheckButton.IsEnabled = false;
        UserCheckProgress.IsActive = true;
        UserCheckStatusText.Text = "Finding the person...";
        try
        {
            // Updates can arrive after the check has ended; they must not replace the summary.
            var finished = false;
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                if (!finished)
                {
                    UserCheckStatusText.Text = $"Checked {p.Done} of {p.Total}...";
                }
            });
            var result = await new UserCheckService(_appAuth.GetTokenAsync) { UsedProducts = _config.Products }.CheckAsync(person, DateTimeOffset.UtcNow, progress, CancellationToken.None);
            finished = true;
            if (result.UserName is null)
            {
                UserCheckStatusText.Text = $"No user found with '{person}' as UPN, email address or object ID.";
                UpdateUserCheckEmptyState("Person not found", "Check the address. Use the UPN if the email address is not found.");
                return;
            }

            _userCheckItems = result.Items;
            ShowResults(_userCheckResults, _userCheckItems, UserCheckOnlyIssuesBox);

            var issues = result.Items.Count(i => i.Result == "Issue");
            var devices = result.Items.Select(i => i.Area).Where(a => a is not "Account" and not "Devices").Distinct().Count();
            UserCheckStatusText.Text = $"{result.UserName}: {issues} issue(s) found across the account and {devices} device(s). Hover over a result to see the permission it needs.";
            UpdateUserCheckEmptyState("No issues", "Every check passed or is n/a. Clear \"Only issues\" to see them.");
        }
        catch (Exception ex)
        {
            UserCheckStatusText.Text = "Check failed: " + ex.Message;
            UpdateUserCheckEmptyState("Check failed", "See the message below.");
        }
        finally
        {
            UserCheckProgress.IsActive = false;
            UserCheckButton.IsEnabled = true;
            QueryEnded();
        }
    }

    /// <summary>Shows all results, or only the issues when the box is checked; sorting is kept by the table.</summary>
    private static void ShowResults(SortableResults<HealthCheckItem> table, List<HealthCheckItem> items, CheckBox onlyIssues)
    {
        table.Clear();
        foreach (var item in items.Where(i => onlyIssues.IsChecked != true || i.Result == "Issue"))
        {
            table.Add(item);
        }
    }

    private void HealthOnlyIssuesBox_Click(object sender, RoutedEventArgs e)
    {
        if (_healthItems.Count > 0)
        {
            ShowResults(_healthResults, _healthItems, HealthOnlyIssuesBox);
            UpdateHealthEmptyState("No issues", "Every check passed or is n/a. Clear \"Only issues\" to see them.");
        }
    }

    private void UserCheckOnlyIssuesBox_Click(object sender, RoutedEventArgs e)
    {
        if (_userCheckItems.Count > 0)
        {
            ShowResults(_userCheckResults, _userCheckItems, UserCheckOnlyIssuesBox);
            UpdateUserCheckEmptyState("No issues", "Every check passed or is n/a. Clear \"Only issues\" to see them.");
        }
    }

    private void UpdateUserCheckEmptyState(string title, string detail)
    {
        UserCheckEmptyTitle.Text = title;
        UserCheckEmptyDetail.Text = detail;
        UserCheckEmptyPanel.Visibility = _userCheckResults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UserCheckResultsList.Visibility = _userCheckResults.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UserCheckExportButton.IsEnabled = _userCheckResults.Count > 0;
    }

    private async void AboutButton_Click(object sender, RoutedEventArgs e)
    {
        var version = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(MainWindow).Assembly.GetName().Version?.ToString(3)
            ?? "unknown";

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
            Margin = new Thickness(0, 8, 0, 0)
        });
        panel.Children.Add(new HyperlinkButton
        {
            Content = "Setup guide",
            NavigateUri = new Uri(SetupGuideUrl),
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 8)
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Free and open source under the MIT License. Tenant Lens only reads data from your tenant.",
            FontSize = 12,
            Style = (Style)Application.Current.Resources["SecondaryTextStyle"],
            TextWrapping = TextWrapping.Wrap
        });

        var dialog = new ContentDialog
        {
            Title = "Tenant Lens",
            Content = panel,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme
        };
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            // Another dialog is already open, for example. An unhandled error would close the app.
            SetStatus("Could not show About: " + ex.Message);
        }
    }

    private async void SharePointSearchButton_Click(object sender, RoutedEventArgs e) => await RunSharePointSearchAsync();

    private async void SharePointUserBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && _sharePointScan is null && SharePointSearchButton.IsEnabled)
        {
            await RunSharePointSearchAsync();
        }
    }

    private async Task RunSharePointSearchAsync()
    {
        // While a search runs, the button stops it.
        if (_sharePointScan is { } running)
        {
            // Shown before the await: the scan may end while cancelling, and its cleanup re-enables the button.
            SharePointSearchButton.IsEnabled = false;
            SharePointStatusText.Text = "Stopping...";
            await running.CancelAsync();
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
        if (!await EnsureConnectedAsync(SharePointStatusText, SharePointSearchButton))
        {
            return;
        }
        QueryStarted();

        _sharePointResults.Clear();
        SharePointWarning.IsOpen = false;
        UpdateSharePointEmptyState("Searching...", "Results appear here as they are found. This can take a long time in a large tenant.");
        SharePointProgress.IsActive = true;
        SharePointSearchButton.Content = "Stop";
        SharePointStatusText.Text = "Finding the person...";
        using var scan = _sharePointScan = new CancellationTokenSource();
        try
        {
            var service = new SharePointAccessService(_appAuth.GetTokenAsync);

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
            QueryEnded();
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
        // Opens HTTPS links only, so a link returned by the server cannot start another program.
        if ((e.OriginalSource as FrameworkElement)?.DataContext is SharePointAccessItem item
            && Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            try
            {
                await Launcher.LaunchUriAsync(uri);
            }
            catch (Exception ex)
            {
                SharePointStatusText.Text = "The link could not be opened: " + ex.Message;
            }
        }
    }

    private async void StorageSearchButton_Click(object sender, RoutedEventArgs e)
    {
        // While a search runs, the button stops it.
        if (_storageScan is { } running)
        {
            // Shown before the await: the search may end while cancelling, and its cleanup re-enables the button.
            StorageSearchButton.IsEnabled = false;
            StorageStatusText.Text = "Stopping...";
            await running.CancelAsync();
            return;
        }

        var megabytes = (StorageMinimumBox.SelectedItem as ComboBoxItem)?.Tag is string size && long.TryParse(size, out var chosenSize) ? chosenSize : 1024;
        var minimum = megabytes * (1L << 20);
        var depth = (StorageDepthBox.SelectedItem as ComboBoxItem)?.Tag is string tag && int.TryParse(tag, out var chosen) ? chosen : 1;
        if (!await EnsureConnectedAsync(StorageStatusText, StorageSearchButton))
        {
            return;
        }
        QueryStarted();

        _storageResults.Clear();
        StorageWarning.IsOpen = false;
        UpdateStorageEmptyState("Searching...", "Reading the size of folders across all sites. In a large tenant this can take a few minutes.");
        StorageProgress.IsActive = true;
        StorageSearchButton.Content = "Stop";
        StorageStatusText.Text = "Listing the sites...";
        using var scan = _storageScan = new CancellationTokenSource();
        try
        {
            var progress = new Progress<SharePointStorageProgress>(p =>
            {
                // Updates can arrive after the search has ended; they must not replace the final message.
                if (ReferenceEquals(_storageScan, scan) && !scan.IsCancellationRequested)
                {
                    StorageStatusText.Text = $"Searched {p.SitesDone:N0} of {p.SitesTotal:N0} sites...";
                }
            });
            var options = new SharePointStorageOptions(minimum, depth);
            var result = await new SharePointStorageService(GraphTokenAsync).SearchAsync(options, progress, scan.Token);
            ShowStorageResult(result, CheckHelpers.Size(minimum));
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested)
        {
            StorageStatusText.Text = "Stopped before the sites were listed.";
            UpdateStorageEmptyState("Stopped", "Search again to start over.");
        }
        catch (Exception ex)
        {
            StorageStatusText.Text = "Search failed: " + ex.Message;
            UpdateStorageEmptyState("Search failed", "See the message below.");
        }
        finally
        {
            _storageScan = null;
            StorageProgress.IsActive = false;
            StorageSearchButton.Content = "Search";
            StorageSearchButton.IsEnabled = true;
            QueryEnded();
        }
    }

    /// <param name="minimum">The minimum size as the user chose it, such as 1 GB.</param>
    private void ShowStorageResult(SharePointStorageResult result, string minimum)
    {
        foreach (var item in result.Items)
        {
            _storageResults.Add(item);
        }

        var scope = $"{result.SitesDone:N0} of {result.SitesTotal:N0} sites searched";
        var shown = result.Found > result.Items.Count ? $"the {result.Items.Count:N0} largest of {result.Found:N0} folders" : $"{result.Found:N0} folder(s)";
        StorageStatusText.Text = result.Found == 0
            ? (result.Stopped ? $"Stopped. No folder found yet ({scope})." : $"No folder of {minimum} or more ({scope}).")
            : $"{(result.Stopped ? "Stopped. " : string.Empty)}Showing {shown} of {minimum} or more, largest first ({scope}). Double-click a folder to open it.";
        UpdateStorageEmptyState(
            result.Stopped ? "Stopped" : "No large folders",
            result.Stopped ? "Nothing was found before the search was stopped." : "No folder reaches the minimum size. Lower it to see more.");

        if (result.Failures.Count > 0)
        {
            const int Shown = 100;
            StorageWarning.Title = $"Results may be incomplete: {result.Failures.Count:N0} place(s) could not be read";
            StorageWarningText.Text = string.Join(Environment.NewLine, result.Failures.Take(Shown))
                + (result.Failures.Count > Shown ? $"{Environment.NewLine}...and {result.Failures.Count - Shown:N0} more." : string.Empty);
            StorageWarning.IsOpen = true;
        }
    }

    private void UpdateStorageEmptyState(string title, string detail)
    {
        StorageEmptyTitle.Text = title;
        StorageEmptyDetail.Text = detail;
        StorageEmptyPanel.Visibility = _storageResults.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StorageResultsList.Visibility = _storageResults.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        StorageExportButton.IsEnabled = _storageResults.Count > 0;
    }

    private async void StorageResultsList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Opens HTTPS links only, so a link returned by the server cannot start another program.
        if ((e.OriginalSource as FrameworkElement)?.DataContext is SharePointFolderItem item
            && Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            try
            {
                await Launcher.LaunchUriAsync(uri);
            }
            catch (Exception ex)
            {
                StorageStatusText.Text = "The link could not be opened: " + ex.Message;
            }
        }
    }
}
