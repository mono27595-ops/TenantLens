using TenantLens.Services;
using Xunit;

namespace TenantLens.Tests;

public class InputTextTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("  jane@contoso.com \r\n", "jane@contoso.com")]
    [InlineData("\u200B jane@contoso.com \uFEFF", "jane@contoso.com")]
    [InlineData("\u2060\u200C\u200D SG-Pilot", "SG-Pilot")]
    [InlineData("ja\tne\u0001@contoso.com", "jane@contoso.com")]
    [InlineData("SG Pilot", "SG Pilot")]
    public void Clean_removes_spaces_and_invisible_characters_copied_with_a_value(string? value, string expected) =>
        Assert.Equal(expected, InputText.Clean(value));

    [Theory]
    [InlineData("0c1a2b3c-4d5e-6f70-8192-a3b4c5d6e7f8", "0c1a2b3c-4d5e-6f70-8192-a3b4c5d6e7f8")]
    [InlineData("{0C1A2B3C-4D5E-6F70-8192-A3B4C5D6E7F8}", "0c1a2b3c-4d5e-6f70-8192-a3b4c5d6e7f8")]
    public void IsObjectId_accepts_a_guid_with_or_without_braces(string value, string expected)
    {
        Assert.True(InputText.IsObjectId(value, out var id));
        Assert.Equal(expected, id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("0c1a2b3c4d5e6f708192a3b4c5d6e7f8")]
    [InlineData("SG-Pilot")]
    public void IsObjectId_rejects_anything_else(string value)
    {
        Assert.False(InputText.IsObjectId(value, out var id));
        Assert.Equal(string.Empty, id);
    }

    [Theory]
    [InlineData("jane@contoso.com")]
    [InlineData("jane.doe+tag@sub.contoso.co.uk")]
    [InlineData("jane_fabrikam.com#EXT#@contoso.onmicrosoft.com")]
    [InlineData("o'neil@contoso.com")]
    public void IsAddress_accepts_addresses_and_guest_upns(string value) => Assert.True(InputText.IsAddress(value));

    [Theory]
    [InlineData("")]
    [InlineData("jane")]
    [InlineData("jane@contoso")]
    [InlineData("jane doe@contoso.com")]
    [InlineData("\"jane\"@contoso.com")]
    [InlineData("jane@contoso.com;bob@contoso.com")]
    [InlineData("jane@-contoso.com")]
    public void IsAddress_rejects_anything_that_is_not_an_address(string value) => Assert.False(InputText.IsAddress(value));

    [Fact]
    public void IsAddress_rejects_addresses_longer_than_the_maximum()
    {
        var local = new string('a', InputText.MaxAddressLength - "@contoso.com".Length + 1);
        Assert.False(InputText.IsAddress(local + "@contoso.com"));
        Assert.True(InputText.IsAddress(local[1..] + "@contoso.com"));
    }

    [Fact]
    public void IsGroupName_checks_length_and_control_characters()
    {
        Assert.True(InputText.IsGroupName("SG – Pilot (EU)"));
        Assert.True(InputText.IsGroupName(new string('x', InputText.MaxGroupNameLength)));
        Assert.False(InputText.IsGroupName(new string('x', InputText.MaxGroupNameLength + 1)));
        Assert.False(InputText.IsGroupName(string.Empty));
        Assert.False(InputText.IsGroupName("SG\nPilot"));
    }

    [Theory]
    [InlineData("0c1a2b3c-4d5e-6f70-8192-a3b4c5d6e7f8", true)]
    [InlineData("contoso.onmicrosoft.com", true)]
    [InlineData("contoso.com", true)]
    [InlineData("contoso", false)]
    [InlineData("contoso .com", false)]
    [InlineData("https://contoso.com", false)]
    [InlineData("", false)]
    public void IsTenantId_accepts_a_guid_or_a_domain(string value, bool expected) =>
        Assert.Equal(expected, InputText.IsTenantId(value));
}
