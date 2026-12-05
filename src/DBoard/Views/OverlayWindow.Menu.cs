using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace DBoard;

internal sealed unsafe partial class OverlayWindow
{
    public event Action<int>? CommandSelected;
    public event Action? PaletteRequested;

    private void RequestPalette()
    {
        if (PaletteRequested is null) ShowContextMenu();
        else PaletteRequested.Invoke();
    }
    private bool menuOpen;
    private DispatcherQueueTimer? holdTimer;
    private bool pendingTouch;
    private bool longPressReady;
    private System.Numerics.Vector2 touchStart;
    private bool hotkeyRegistered;

    private void InitializeMenu()
    {
        hotkeyRegistered = RegisterHotKey(window, 1, 0x0002 | 0x0004 | 0x4000, 0x79); // Ctrl+Shift+F10
        holdTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        holdTimer.Interval = TimeSpan.FromMilliseconds(650);
        holdTimer.IsRepeating = false;
        holdTimer.Tick += (_, _) =>
        {
            if (!pendingTouch || disposed) return;
            pendingTouch = false;
            drawing = false;
            // Open after release so the release itself cannot select/dismiss the popup.
            longPressReady = true;
        };
    }

    public void Hide() => ShowWindow(window,0);
    public void Show() => ShowWindow(window,4);

    private void ShowContextMenu()
    {
        if (disposed || menuOpen) return;
        menuOpen = true;
        drawing = pendingTouch = longPressReady = false;
        holdTimer?.Stop();
        ink.End();
        ReleaseCapture();
        nint menu = CreatePopupMenu();
        if (menu == 0) { menuOpen = false; return; }
        try
        {
            AppendMenuW(menu,0,1,Texts.Get("Blackboard"));
            AppendMenuW(menu,0,2,Texts.Get("Whiteboard"));
            AppendMenuW(menu,0,7,Texts.Get("Greenboard"));
            AppendMenuW(menu,0,3,Texts.Get(passThrough ? "BackToDrawing" : "Interact"));
            AppendMenuW(menu,0x800,0,null);
            AddSubmenu(menu,"InkTool",100,new[]{"Pen","Marker","Eraser"},ink.Tool);
            AddSubmenu(menu,"PenStyle",200,new[]{"Solid","Dotted","Thick","Rounded"},ink.PenStyle);
            AddSubmenu(menu,"PenColor",300,new[]{"White","Black","Red","Blue","Green","Yellow"},-1);
            AddSubmenu(menu,"MarkerColor",400,new[]{"Yellow","Green","Pink","SkyBlue"},-1);
            AddSubmenu(menu,"EraserSize",500,new[]{"SmallEraser","MediumEraser","LargeEraser"},ink.EraserSize==14?0:ink.EraserSize==58?2:1);
            AppendMenuW(menu,0x800,0,null);
            AppendMenuW(menu,0,9,Texts.Get("OpenBoard"));
            AppendMenuW(menu,0,8,Texts.Get("SaveBoard"));
            AppendMenuW(menu,0,6,Texts.Get("ExportPng"));
            AppendMenuW(menu,0,4,Texts.Get("ShowToolbar"));
            AppendMenuW(menu,0,5,Texts.Get("CloseBoard"));
            GetCursorPos(out var cursor);
            SetForegroundWindow(window);
            int command = TrackPopupMenuEx(menu,0x100|2,cursor.X,cursor.Y,window,0);
            // Destroy the popup before changing/discarding its owner or invoking a file/dialog UI.
            if (command != 0)
                DispatcherQueue.GetForCurrentThread().TryEnqueue(() => CommandSelected?.Invoke(command));
        }
        finally
        {
            DestroyMenu(menu);
            menuOpen = false;
        }
    }

    private static void AddSubmenu(nint parent,string label,int first,string[] keys,int selected)
    {
        nint submenu = CreatePopupMenu();
        if (submenu == 0) return;
        for (int i=0;i<keys.Length;i++) AppendMenuW(submenu,i==selected?8u:0u,(nuint)(first+i),Texts.Get(keys[i]));
        if (!AppendMenuW(parent,0x10,(nuint)submenu,Texts.Get(label))) DestroyMenu(submenu);
    }

    [LibraryImport("user32.dll")] private static partial nint CreatePopupMenu();
    [LibraryImport("user32.dll",StringMarshalling=StringMarshalling.Utf16)]
    [return:MarshalAs(UnmanagedType.Bool)] private static partial bool AppendMenuW(nint menu,uint flags,nuint id,string? text);
    [LibraryImport("user32.dll")] private static partial int TrackPopupMenuEx(nint menu,uint flags,int x,int y,nint owner,nint parameters);
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyMenu(nint menu);
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out Point point);
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool RegisterHotKey(nint hwnd,int id,uint modifiers,uint key);
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool UnregisterHotKey(nint hwnd,int id);
}
