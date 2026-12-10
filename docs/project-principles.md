# Project principles

These are the main assumptions behind Tenant Lens. Every feature and change must follow them.

- **Purpose.** The program provides functionality that is hard or impossible to get through the graphical interfaces of the Microsoft admin centers (Microsoft 365, Entra ID, Intune, Exchange, etc.).
- **User interface.** The program has a modern graphical user interface built with WinUI 3 (Windows App SDK).
- **Read-only access.** The program uses only read-only permissions in the tenant (for example, Microsoft Graph `*.Read.All` scopes). It never creates, modifies or deletes tenant objects or configuration.
- **Security first.** Where several technical solutions exist, the program uses the most secure one. For example, it uses certificate-based or delegated authentication instead of client secrets, and it never stores credentials in plain text.
- **Secure tenant configuration.** The documentation includes step-by-step instructions for any configuration needed on the tenant side, such as app registration and permission consent. These instructions always describe the most secure approach available.
- **Least privilege.** The program asks only for the minimum set of permissions each feature needs. The documentation lists every permission and explains why it's required.
- **No external data transfer.** Tenant data is processed locally on the user's machine and is never sent to third-party services.
- **Supported platform.** The program runs on Windows 10 version 1809 (build 17763) or later, and on Windows 11.
- **Target audience.** The program is meant for IT administrators who already have the appropriate technical knowledge and admin roles in their organization's tenant.
