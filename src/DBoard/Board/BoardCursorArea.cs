using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace DBoard;

/// <summary>Holds the board's canvas so the pointer over it can be the pen ring or the eraser square.</summary>
internal sealed partial class BoardCursorArea : Grid
{
    public InputCursor? Cursor
    {
        get => ProtectedCursor;
        set => ProtectedCursor = value;
    }
}
