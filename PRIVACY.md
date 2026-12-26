# Privacy policy

Tenant Lens doesn't collect, store or share personal data, telemetry or usage analytics. It has no server of its own, and nothing it reads from your tenant leaves your PC unless you export it.

## Data stored on your PC

Tenant Lens keeps two files in `%LOCALAPPDATA%\TenantLens`:

- `config.json`: the Tenant ID, Client ID and certificate thumbprint you entered, the theme, the products your tenant uses and the secure mode setting. It holds no password, secret or token.
- `error.log`, only if the app closes unexpectedly: the type of each error and where in the code it happened. It doesn't hold error messages, search results or sign-in data.

Sign-in tokens are kept in memory only and are gone when the app closes or disconnects. The certificate's key stays in the TPM or with Windows Hello; Tenant Lens asks Windows to sign with it and never reads the key.

Search results are shown in the app and kept in memory. They are written to disk only when you select **Export to Excel**, to the file you choose. Exported files can contain sensitive tenant data: store them where others cannot read them, share them only with people allowed to see that data, and delete them when no longer needed.

## Network requests

Tenant Lens connects only to Microsoft services of your own tenant, and only when you run a query or connect. All requests are read-only.

- **Microsoft Entra ID** (`login.microsoftonline.com`), to sign in as your app registration with its certificate.
- **Microsoft Graph** (`graph.microsoft.com`), for every tab.
- **SharePoint Online** (your tenant's `sharepoint.com` sites), for the SharePoint access tab.
- **Microsoft Defender for Endpoint API** (`api.securitycenter.microsoft.com`), for the Defender for Endpoint checks of the Tenant check and User checker.
- **DNS**, through the DNS servers Windows uses, to read the SPF, DMARC and DKIM records of your tenant's domains in the Tenant check.

Selecting the repository link in **About** opens it in your browser; Tenant Lens itself doesn't contact GitHub.

## Contact

Questions or issues can be reported at https://github.com/mono27595-ops/TenantLens/issues.
