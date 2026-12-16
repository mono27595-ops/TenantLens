using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;

namespace TenantLens.Controls;

/// <summary>
/// Shows a tenant check result's icon only when the result matches the converter parameter (Pass, Issue or n/a).
/// Each icon is a separate element with a ThemeResource colour in XAML, so the colours follow the theme chosen in
/// Settings, which a brush picked in code would not.
/// </summary>
internal sealed partial class ResultIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        string.Equals(value as string, parameter as string, StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}
