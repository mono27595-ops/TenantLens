using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace TenantLens;

/// <summary>
/// A result list whose column headers sort it when clicked: once for A to Z, again for Z to A.
/// Items added while it is sorted go straight to their place, so results that stream in stay in order.
/// Dragging the line between two column headers changes the column's width in the header and every row.
/// Right-clicking a row offers to copy any of its fields, or the whole row; Ctrl+C copies the selected row.
/// </summary>
internal sealed class SortableResults<T>
{
    private sealed record Column(string Title, Func<T, string> Value, FontIcon Arrow);

    private static readonly StringComparer Compare = StringComparer.CurrentCultureIgnoreCase;

    private const double MinColumnWidth = 48;

    /// <summary>The narrowest the column that fills the rest of the width may get before the table scrolls sideways.</summary>
    private const double MinFillColumnWidth = 200;

    private readonly List<Column> _columns = new();
    private readonly Grid _header;
    private readonly ListView _list;
    private Column? _sortedBy;
    private bool _descending;
    private bool _resized;
    private ScrollViewer? _scroll;
    private FrameworkElement? _table;

    public ObservableCollection<T> Items { get; } = new();

    /// <param name="header">Grid whose column definitions match the rows of the list; it gets one header button per column.</param>
    /// <param name="list">The list showing the items. Its item template must be a Grid with the same columns.</param>
    public SortableResults(Grid header, ListView list, Style buttonStyle, params (string Title, Func<T, string> Value)[] columns)
    {
        _header = header;
        _list = list;
        list.ItemsSource = Items;
        list.ContextRequested += OnContextRequested;
        var copy = new KeyboardAccelerator { Key = Windows.System.VirtualKey.C, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        copy.Invoked += (_, e) =>
        {
            if (_list.SelectedItem is T item)
            {
                CopyToClipboard(RowText(item));
                e.Handled = true;
            }
        };
        list.KeyboardAccelerators.Add(copy);
        // Otherwise WinUI shows "Ctrl+C" in a tooltip wherever the pointer rests on the list.
        list.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        list.ContainerContentChanging += (_, e) =>
        {
            if (_resized && e.ItemContainer?.ContentTemplateRoot is Grid row)
            {
                CopyWidths(row);
            }
        };

        for (var i = 0; i < columns.Length; i++)
        {
            var arrow = new FontIcon { FontSize = 10, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            var column = new Column(columns[i].Title, columns[i].Value, arrow);
            _columns.Add(column);

            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(new TextBlock { Text = column.Title, VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(arrow);

            var button = new Button { Content = content, Style = buttonStyle };
            ToolTipService.SetToolTip(button, "Sort by " + column.Title);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, column.Title);
            button.Click += (_, _) => SortBy(column);
            Grid.SetColumn(button, i);
            header.Children.Add(button);

            // The last column fills the rest of the width, so it has no handle of its own.
            if (i < columns.Length - 1)
            {
                AddResizeHandle(i);
            }
        }
    }

    private void AddResizeHandle(int index)
    {
        var handle = new ColumnResizeHandle
        {
            // Fills the gap between this column and the next.
            Width = _header.ColumnSpacing,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, -_header.ColumnSpacing, 0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };
        // Above the next header button, which reaches slightly into the gap.
        Canvas.SetZIndex(handle, 1);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(handle, "Resize " + _columns[index].Title);
        handle.Children.Add(new Border
        {
            Width = 1,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["ColumnResizeLineStyle"]
        });
        ToolTipService.SetToolTip(handle, "Drag to change the column width");
        Grid.SetColumn(handle, index);
        _header.Children.Add(handle);

        double startX = 0, startWidth = 0;
        var dragging = false;
        handle.PointerPressed += (_, e) =>
        {
            FixWidths();
            startX = e.GetCurrentPoint(_header).Position.X;
            startWidth = _header.ColumnDefinitions[index].Width.Value;
            dragging = handle.CapturePointer(e.Pointer);
            e.Handled = true;
        };
        handle.PointerMoved += (_, e) =>
        {
            if (!dragging)
            {
                return;
            }

            // Keep every column at least the minimum width, including the last one that fills the rest.
            // When the table can scroll sideways, a column can grow past the window and the table grows with it.
            var others = _header.ColumnDefinitions.Where((c, i) => i != index && i < _header.ColumnDefinitions.Count - 1).Sum(c => c.Width.Value);
            var spacing = _header.ColumnSpacing * (_header.ColumnDefinitions.Count - 1);
            var max = _table is not null
                ? double.MaxValue
                : Math.Max(MinColumnWidth, _header.ActualWidth - others - spacing - MinColumnWidth);
            var width = Math.Clamp(startWidth + e.GetCurrentPoint(_header).Position.X - startX, MinColumnWidth, max);
            _header.ColumnDefinitions[index].Width = new GridLength(width);
            UpdateTableWidth();
            foreach (var row in RealizedRows())
            {
                CopyWidths(row);
            }
            e.Handled = true;
        };
        void Stop(object sender, PointerRoutedEventArgs e)
        {
            dragging = false;
            handle.ReleasePointerCaptures();
        }
        handle.PointerReleased += Stop;
        handle.PointerCaptureLost += Stop;
    }

    /// <summary>Turns the columns into fixed widths as they are shown now, except the last, which keeps filling the rest.</summary>
    private void FixWidths()
    {
        var columns = _header.ColumnDefinitions;
        for (var i = 0; i < columns.Count - 1; i++)
        {
            if (!columns[i].Width.IsAbsolute)
            {
                columns[i].Width = new GridLength(columns[i].ActualWidth);
            }
        }
        columns[^1].Width = new GridLength(1, GridUnitType.Star);
        _resized = true;
    }

    private IEnumerable<Grid> RealizedRows() =>
        _list.ItemsPanelRoot?.Children.OfType<ListViewItem>().Select(c => c.ContentTemplateRoot).OfType<Grid>() ?? Enumerable.Empty<Grid>();

    private void CopyWidths(Grid row)
    {
        var count = Math.Min(row.ColumnDefinitions.Count, _header.ColumnDefinitions.Count);
        for (var i = 0; i < count; i++)
        {
            row.ColumnDefinitions[i].Width = _header.ColumnDefinitions[i].Width;
        }
    }

    /// <summary>Shows a menu to copy a field or the whole row of the item that was right-clicked.</summary>
    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if ((args.OriginalSource as FrameworkElement)?.DataContext is not T item)
        {
            return;
        }

        _list.SelectedItem = item;
        var menu = new MenuFlyout();
        foreach (var column in _columns)
        {
            var value = column.Value(item) ?? string.Empty;
            var copyField = new MenuFlyoutItem { Text = "Copy " + column.Title, IsEnabled = value.Length > 0 };
            ToolTipService.SetToolTip(copyField, value.Length > 200 ? value[..200] + "…" : value);
            copyField.Click += (_, _) => CopyToClipboard(value);
            menu.Items.Add(copyField);
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        var copyRow = new MenuFlyoutItem { Text = "Copy row", KeyboardAcceleratorTextOverride = "Ctrl+C" };
        copyRow.Click += (_, _) => CopyToClipboard(RowText(item));
        menu.Items.Add(copyRow);

        MenuTheme.Apply(menu, _list);
        if (args.TryGetPosition(_list, out var point))
        {
            menu.ShowAt(_list, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        }
        else
        {
            menu.ShowAt(_list.ContainerFromItem(item) as FrameworkElement ?? _list);
        }
        args.Handled = true;
    }

    /// <summary>The fields of a row separated by tabs, so it pastes into separate cells in Excel. Line breaks become "; ".</summary>
    private string RowText(T item) =>
        string.Join("\t", _columns.Select(c => (c.Value(item) ?? string.Empty).Replace("\r\n", "; ").Replace("\n", "; ").Replace("\t", " ")));

    private static void CopyToClipboard(string text)
    {
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
        // Keeps the text on the clipboard after the app is closed.
        Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
    }

    /// <summary>
    /// Makes the table as wide as the window when its columns fit, and otherwise as wide as the columns need,
    /// with a horizontal scroll bar.
    /// </summary>
    /// <param name="scroll">A ScrollViewer that scrolls only sideways and holds the table.</param>
    /// <param name="table">The element holding the header and the list.</param>
    public void EnableHorizontalScroll(ScrollViewer scroll, FrameworkElement table)
    {
        _scroll = scroll;
        _table = table;
        scroll.SizeChanged += (_, _) => UpdateTableWidth();
        _header.SizeChanged += (_, _) => UpdateTableWidth();
    }

    private void UpdateTableWidth()
    {
        if (_scroll is null || _table is null || _scroll.ActualWidth <= 0)
        {
            return;
        }

        // Fixed columns at their width, the filling column at its minimum, plus the gaps and the margins around the header.
        var columns = _header.ColumnDefinitions;
        var needed = columns.Sum(c => c.Width.IsAbsolute ? c.Width.Value : MinFillColumnWidth)
            + _header.ColumnSpacing * (columns.Count - 1);
        var margins = _table.ActualWidth > 0 && _header.ActualWidth > 0 ? _table.ActualWidth - _header.ActualWidth : 56;
        var width = Math.Max(_scroll.ActualWidth, needed + margins);
        if (Math.Abs(_table.Width - width) > 0.5 || double.IsNaN(_table.Width))
        {
            _table.Width = width;
        }
    }

    public int Count => Items.Count;

    public void Clear() => Items.Clear();

    public void Add(T item)
    {
        if (_sortedBy is null)
        {
            Items.Add(item);
            return;
        }

        // After the last equal item, so the order they arrived in is kept among equals.
        int low = 0, high = Items.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (CompareItems(Items[middle], item) <= 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        Items.Insert(low, item);
    }

    /// <summary>The visible columns and rows in their current order, for export.</summary>
    public (List<string> Headers, List<List<string>> Rows) ToTable(params (string Title, Func<T, string> Value)[] extra)
    {
        var columns = _columns.Select(c => (c.Title, c.Value)).Concat(extra).ToList();
        return (columns.Select(c => c.Title).ToList(),
                Items.Select(item => columns.Select(c => c.Value(item) ?? string.Empty).ToList()).ToList());
    }

    private void SortBy(Column column)
    {
        _descending = _sortedBy == column && !_descending;
        _sortedBy = column;

        foreach (var c in _columns)
        {
            c.Arrow.Visibility = c == column ? Visibility.Visible : Visibility.Collapsed;
        }
        column.Arrow.Glyph = _descending ? "\uE70D" : "\uE70E"; // Chevron down or up

        // OrderBy keeps equal items in their current order.
        var sorted = (_descending
            ? Items.OrderByDescending(column.Value, Compare)
            : Items.OrderBy(column.Value, Compare)).ToList();
        Items.Clear();
        foreach (var item in sorted)
        {
            Items.Add(item);
        }
    }

    private int CompareItems(T a, T b)
    {
        var result = Compare.Compare(_sortedBy!.Value(a), _sortedBy.Value(b));
        return _descending ? -result : result;
    }
}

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

/// <summary>The handle between two column headers; it shows the left-right resize pointer.</summary>
internal sealed class ColumnResizeHandle : Grid
{
    public ColumnResizeHandle()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
    }
}
