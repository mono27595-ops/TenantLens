using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace TenantLens.Services;

/// <summary>
/// Cleans and checks what is typed or pasted into the app's fields before it is used in a query.
/// Values are also escaped where they are placed in a query; these checks reject anything that is
/// not a plausible address, name or ID in the first place.
/// </summary>
public static partial class InputText
{
    /// <summary>Longest email address or UPN accepted (RFC 5321).</summary>
    public const int MaxAddressLength = 254;

    /// <summary>Longest Entra ID group name.</summary>
    public const int MaxGroupNameLength = 256;

    /// <summary>
    /// Removes spaces, line breaks and invisible characters (zero-width spaces, byte order marks) from the start
    /// and end, as often copied along with a value, and control characters anywhere.
    /// </summary>
    public static string Clean(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var text = new string(value.Where(c => !char.IsControl(c)).ToArray());
        string before;
        do
        {
            before = text;
            text = text.Trim().Trim('\u200B', '\u200C', '\u200D', '\u2060', '\uFEFF');
        }
        while (text != before);

        return text;
    }

    /// <summary>True for an object ID (GUID), given in its usual form, with or without braces.</summary>
    public static bool IsObjectId(string value, out string id)
    {
        var ok = Guid.TryParseExact(value, "D", out var guid) || Guid.TryParseExact(value, "B", out guid);
        id = ok ? guid.ToString("D") : string.Empty;
        return ok;
    }

    /// <summary>True for a plausible email address or UPN, including guest UPNs such as jane_contoso.com#EXT#@tenant.</summary>
    public static bool IsAddress(string value) => value.Length <= MaxAddressLength && AddressPattern().IsMatch(value);

    /// <summary>True for a group name: not empty, not too long, no control characters.</summary>
    public static bool IsGroupName(string value) =>
        value.Length is > 0 and <= MaxGroupNameLength && !value.Any(char.IsControl);

    /// <summary>True for a tenant ID: a GUID or a domain name such as contoso.onmicrosoft.com.</summary>
    public static bool IsTenantId(string value) => IsObjectId(value, out _) || DomainPattern().IsMatch(value);

    // Local part: the characters Entra ID allows in a UPN or that are valid in an address (no spaces, quotes,
    // brackets, commas, semicolons or backslashes). Domain: letters, digits and hyphens, separated by dots.
    [GeneratedRegex(@"^[A-Za-z0-9!#$%&'*+/=?^_`{|}~.-]+@(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,63}$")]
    private static partial Regex AddressPattern();

    [GeneratedRegex(@"^(?=.{1,253}$)(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,63}$")]
    private static partial Regex DomainPattern();
}
