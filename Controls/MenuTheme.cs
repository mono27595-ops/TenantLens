using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TenantLens.Controls;

/// <summary>Menus open in a separate layer, so they are given the theme of the element they belong to.</summary>
internal static class MenuTheme
{
    public static void Apply(MenuFlyout menu, FrameworkElement owner)
    {
        var style = new Style(typeof(MenuFlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, owner.ActualTheme));
        menu.MenuFlyoutPresenterStyle = style;
    }
}
