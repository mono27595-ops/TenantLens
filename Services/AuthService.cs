using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Identity.Client;

namespace TenantEmailFinder.Services;

public sealed class AuthService
{
    private static readonly string[] Scopes = { "User.Read.All", "Group.Read.All", "Directory.Read.All" };
    private IPublicClientApplication? _app;
    private (string ClientId, string TenantId) _configured;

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

        var interactive = await _app.AcquireTokenInteractive(scopes)
            .WithUseEmbeddedWebView(false)
            .ExecuteAsync();
        return interactive.AccessToken;
    }
}
