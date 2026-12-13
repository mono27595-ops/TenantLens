using System.Collections.Generic;
using System.Linq;
using TenantLens.Services;
using Xunit;

namespace TenantLens.Tests;

public class ProductsTests
{
    private static List<string> Names(IReadOnlyCollection<string> products) => Products.PermissionsFor(products).Select(p => $"{p.Api}|{p.Name}").ToList();

    [Fact]
    public void Entra_ID_alone_needs_only_the_narrow_read_permissions()
    {
        var names = Names(new List<string>());

        Assert.Contains("Microsoft Graph|User.Read.All", names);
        Assert.Contains("Microsoft Graph|AuditLog.Read.All", names);
        Assert.DoesNotContain("Microsoft Graph|Directory.Read.All", names);
        Assert.DoesNotContain(names, n => n.Contains("DeviceManagement", System.StringComparison.Ordinal) || n.StartsWith("WindowsDefenderATP", System.StringComparison.Ordinal));
        Assert.All(Products.PermissionsFor(new List<string>()), p => Assert.Contains(".Read", p.Name, System.StringComparison.Ordinal));
    }

    [Fact]
    public void SharePoint_replaces_the_narrow_directory_permissions_with_Directory_Read_All()
    {
        var names = Names(new List<string> { Products.SharePoint });

        Assert.Contains("Microsoft Graph|Directory.Read.All", names);
        Assert.DoesNotContain("Microsoft Graph|User.Read.All", names);
        Assert.Contains("SharePoint|Sites.Read.All", names);
        Assert.Contains("Microsoft Graph|Sites.Read.All", names);
    }

    [Fact]
    public void Every_product_adds_its_permissions_and_all_are_read_only_and_unique()
    {
        var all = Products.PermissionsFor(Products.All.Select(p => p.Name).ToList());
        var names = all.Select(p => $"{p.Api}|{p.Name}").ToList();

        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.All(all, p => Assert.Contains(".Read", p.Name, System.StringComparison.Ordinal));
        Assert.All(all, p => Assert.False(string.IsNullOrWhiteSpace(p.Reason)));
        foreach (var expected in new[]
        {
            "Microsoft Graph|IdentityRiskyUser.Read.All", "Microsoft Graph|IdentityRiskyServicePrincipal.Read.All",
            "Microsoft Graph|OnPremDirectorySynchronization.Read.All", "Microsoft Graph|DeviceManagementManagedDevices.Read.All",
            "Microsoft Graph|ExchangeMessageTrace.Read.All", "Microsoft Graph|SecurityIncident.Read.All",
            "Microsoft Graph|SecurityIdentitiesSensors.Read.All", "Microsoft Graph|eDiscovery.Read.All",
            "WindowsDefenderATP|Machine.Read.All", "WindowsDefenderATP|Alert.Read.All",
        })
        {
            Assert.Contains(expected, names);
        }
    }

    [Fact]
    public void Entra_ID_P2_includes_P1_and_the_order_follows_the_list_of_products()
    {
        Assert.Equal(new[] { Products.EntraP1, Products.EntraP2 }, Products.Known(new[] { Products.EntraP2 }));
        Assert.Equal(new[] { Products.EntraP1, Products.Intune }, Products.Known(new[] { Products.Intune, Products.EntraP1 }));
        Assert.Equal(new[] { Products.EntraP2 }, Products.IncludedBy(Products.EntraP1));
        Assert.Empty(Products.IncludedBy(Products.Intune));
    }

    [Fact]
    public void The_text_list_groups_permissions_by_API_and_unknown_products_are_dropped()
    {
        var text = Products.PermissionsText(new List<string> { Products.DefenderEndpoint });

        Assert.StartsWith("Microsoft Graph", text, System.StringComparison.Ordinal);
        Assert.Contains("WindowsDefenderATP", text, System.StringComparison.Ordinal);
        Assert.Contains("  Machine.Read.All - ", text, System.StringComparison.Ordinal);
        Assert.Equal(new[] { Products.Intune }, Products.Known(new[] { Products.Intune, "Other", Products.Intune }));
        Assert.Empty(Products.Known(null));
        Assert.True(Products.Covers(new List<string> { Products.Intune }, new[] { Products.Intune }));
        Assert.False(Products.Covers(new List<string>(), new[] { Products.Intune }));
    }
}
