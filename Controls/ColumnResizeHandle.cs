using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace TenantLens.Controls;

/// <summary>The handle between two column headers; it shows the left-right resize pointer.</summary>
internal sealed partial class ColumnResizeHandle : Grid
{
    public ColumnResizeHandle()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
    }
}
