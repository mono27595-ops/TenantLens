# Project principles

These are the main assumptions behind Tenant Lens. Every feature and change must follow them.

- **Purpose.** The program provides functionality that is either inconvenient or impossible to get through the graphical interfaces of various administrative panels.
- **User interface.** The program has a modern graphical user interface built with WinUI 3 (Windows App SDK).
- **Read-only access.** The program uses only read-only permissions (for example, Microsoft Graph `*.Read.All` scopes). It never creates, modifies or deletes objects or configuration.
- **Security first.** Where several technical solutions exist, the program uses the most secure one. For example, it uses certificate-based authentication, and it never stores credentials in plain text.
- **Secure tenant configuration.** The documentation includes step-by-step instructions for any configuration needed on the tenant side, such as app registration and permission consent.
- **Least privilege.** The program asks only for the minimum set of permissions each feature needs. The documentation lists every permission and explains why it's required.
- **No external data transfer.** Data is processed locally on the user's machine and is never sent to third-party services.
- **Supported platform.** The program requires Windows 10 version 1809 or later, a certificate whose key is protected by Windows Hello or kept in a TPM 2.0 (recommended; a TPM is not required), and Windows Hello set up for the Windows account that runs it.
- **Target audience.** The program is meant for IT administrators who already have the appropriate technical knowledge and admin roles in their organization's tenant.
