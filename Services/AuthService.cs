using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Identity.Client;

namespace TenantEmailFinder.Services;

public sealed class AuthService
{
    private static readonly string[] Scopes = { "User.Read.All", "Group.Read.All", "Directory.Read.All" };
    private IPublicClientApplication? _app;

    public void Configure(string clientId, string tenantId)
    {
        _app = PublicClientApplicationBuilder
            .Create(clientId)
            .WithAuthority(AzureCloudInstance.AzurePublic, tenantId)
            .WithRedirectUri("http://localhost")
            .Build();
    }

    public async Task<string> GetAccessTokenAsync()
    {
        if (_app is null)
        {
            throw new InvalidOperationException("Authentication is not configured.");
        }

        var account = (await _app.GetAccountsAsync()).FirstOrDefault();
        if (account is not null)
        {
            try
            {
                var silent = await _app.AcquireTokenSilent(Scopes, account).ExecuteAsync();
                return silent.AccessToken;
            }
            catch (MsalUiRequiredException)
            {
            }
            catch (MsalException)
            {
            }
        }

        var interactive = await _app.AcquireTokenInteractive(Scopes)
            .WithUseEmbeddedWebView(false)
            .ExecuteAsync();
        return interactive.AccessToken;
    }
}
