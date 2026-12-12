using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace WinFloat.App.Views;

/// <summary>Grid exposing WinUI 3 ProtectedCursor so borderless windows can display native resize cursors.</summary>
public sealed class CursorGrid : Grid
{
    public void SetCursor(InputCursor? cursor) => ProtectedCursor = cursor;
}
