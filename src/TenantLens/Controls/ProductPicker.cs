using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TenantLens.Services;

namespace TenantLens.Controls;

/// <summary>
/// A checkbox for each product Tenant Lens can read, with what it turns on. Used at the first start and in Settings.
/// </summary>
internal sealed class ProductPicker
{
    private readonly List<CheckBox> _boxes = new();

    // "Included in ..." under a product, shown while a product that includes it is checked.
    private readonly Dictionary<CheckBox, TextBlock> _includedNotes = new();

    public ProductPicker(IEnumerable<string>? selected)
    {
        var chosen = selected?.ToHashSet() ?? new HashSet<string>();
        Panel.Children.Add(new TextBlock
        {
            Text = "Microsoft Entra ID is always included. Tabs and checks for products you do not choose are hidden.",
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["SecondaryTextStyle"],
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 4)
        });

        foreach (var product in Products.All)
        {
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = product.Name });
            content.Children.Add(new TextBlock
            {
                Text = product.Description,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["SecondaryTextStyle"]
            });
            var note = new TextBlock { FontSize = 12, Visibility = Visibility.Collapsed, Style = (Style)Application.Current.Resources["SecondaryTextStyle"] };
            content.Children.Add(note);
            var box = new CheckBox { Content = content, Tag = product.Name, IsChecked = chosen.Contains(product.Name) };
            _includedNotes[box] = note;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, product.Name);
            box.Checked += (_, _) => UpdateIncluded();
            box.Unchecked += (_, _) => UpdateIncluded();
            _boxes.Add(box);
            Panel.Children.Add(box);
        }

        UpdateIncluded();
    }

    /// <summary>
    /// A product that a checked product includes (P1 in P2) is checked and locked, and says why, so the choice cannot
    /// contradict itself.
    /// </summary>
    private void UpdateIncluded()
    {
        foreach (var box in _boxes)
        {
            var by = Products.IncludedBy((string)box.Tag).Where(p => _boxes.Any(b => (string)b.Tag == p && b.IsChecked == true)).ToList();
            // A disabled control shows no tooltip, so the reason is a line under the product.
            box.IsEnabled = by.Count == 0;
            _includedNotes[box].Text = $"Included in {string.Join(", ", by)}.";
            _includedNotes[box].Visibility = by.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (by.Count > 0)
            {
                box.IsChecked = true;
            }
        }
    }

    public StackPanel Panel { get; } = new() { Spacing = 4 };

    public List<string> Selected => Products.Known(_boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag));
}
