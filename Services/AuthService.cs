using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Broker;

namespace TenantLens.Services;

public sealed class AuthService
{
    private static readonly string[] Scopes = { "User.Read.All", "Group.Read.All", "Directory.Read.All" };
    private readonly Func<IntPtr> _parentWindow;
    private IPublicClientApplication? _app;
    private (string ClientId, string TenantId) _configured;

    /// <param name="parentWindow">Returns the handle of the window that owns the Windows sign-in dialog.</param>
    public AuthService(Func<IntPtr> parentWindow)
    {
        _parentWindow = parentWindow;
    }

    public void Configure(string clientId, string tenantId)
    {
        // Rebuilding the app would drop its token cache and force a new sign-in on every search.
        if (_app is not null && _configured == (clientId, tenantId))
        {
            return;
        }

        _configured = (clientId, tenantId);
        _app = PublicClientApplicationBuilder
            .Create(clientId)
            .WithAuthority(AzureCloudInstance.AzurePublic, tenantId)
            .WithRedirectUri("http://localhost")
            // Sign in through the Windows account broker (WAM). It uses its own redirect URI, which must be
            // in the app registration: ms-appx-web://microsoft.aad.brokerplugin/{client ID}
            .WithBroker(new BrokerOptions(BrokerOptions.OperatingSystems.Windows) { Title = "Tenant Lens" })
            .WithParentActivityOrWindow(_parentWindow)
            .Build();
    }

    public async Task<string> GetAccessTokenAsync(string[]? scopes = null)
    {
        if (_app is null)
        {
            throw new InvalidOperationException("Authentication is not configured.");
        }

        scopes ??= Scopes;
        var account = (await _app.GetAccountsAsync()).FirstOrDefault();
        if (account is not null)
        {
            try
            {
                var silent = await _app.AcquireTokenSilent(scopes, account).ExecuteAsync();
                return silent.AccessToken;
            }
            catch (MsalUiRequiredException)
            {
            }
            catch (MsalException)
            {
            }
        }

        var request = _app.AcquireTokenInteractive(scopes).WithUseEmbeddedWebView(false);

        // Let the user choose the account first, as it may differ from the one signed in to Windows.
        // Later prompts, such as for the other tab's permissions, stay with that account.
        request = account is null ? request.WithPrompt(Prompt.SelectAccount) : request.WithAccount(account);
        return (await request.ExecuteAsync()).AccessToken;
    }
}
