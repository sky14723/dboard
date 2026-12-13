using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace DBoard;

// A true per-pixel-alpha desktop overlay. No WebView, WPF transparency or screenshot background.
internal sealed unsafe partial class OverlayWindow : IDisposable
{
    private static OverlayWindow? instance;
    private static bool registered;
    private const string ClassName = "DBoardInkOverlay";
    private readonly BoardInk ink;
    private readonly DispatcherQueueTimer timer;
    private readonly nint window, memoryDc, bitmap, oldBitmap;
    private readonly nint pixels;
    private readonly RectInt32 bounds;
    private readonly CanvasRenderTarget target;
    private readonly Windows.Storage.Streams.Buffer pixelBuffer;
    private bool dirty = true, disposed, drawing, passThrough;
    private uint activePointer;
    private readonly float scale;
    public float Width => bounds.Width / scale;
    public float Height => bounds.Height / scale;
    public float Dpi => scale*96;

    public bool PassThrough
    {
        get => passThrough;
        set
        {
            passThrough = value;
            int style = Native.GetWindowLongW(window,-20);
            Native.SetWindowLongW(window,-20,value ? style|0x20 : style&~0x20);
            if (value) { drawing = false; ink.End(); }
        }
    }

    public OverlayWindow(BoardInk ink, AppWindow owner)
    {
        this.ink = ink;
        bounds = DisplayArea.GetFromWindowId(owner.Id,DisplayAreaFallback.Nearest).OuterBounds;
        scale = GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(owner.Id))/96f;
        if (scale <= 0) scale = 1;
        var module = GetModuleHandleW(null);
        if (!registered)
        {
            fixed (char* name = ClassName)
            {
                var wc = new WindowClass {Size=(uint)sizeof(WindowClass),Procedure=&WindowProcedure,Instance=module,Name=name};
                if (RegisterClassExW(&wc) == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            }
            registered = true;
        }
        window = CreateWindowExW(0x00080000|0x00000080|0x00000008,ClassName,"DBoard overlay",0x80000000,
            bounds.X,bounds.Y,bounds.Width,bounds.Height,0,0,module,0);
        if (window == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        instance = this;
        InitializeMenu();
        var screen = GetDC(0);
        try
        {
            memoryDc = CreateCompatibleDC(screen);
            var info = new BitmapInfo
            {
                Size=40,Width=bounds.Width,Height=-bounds.Height,Planes=1,BitCount=32
            };
            bitmap = CreateDIBSection(screen,ref info,0,out pixels,0,0);
            if (memoryDc == 0 || bitmap == 0 || pixels == 0)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            oldBitmap = SelectObject(memoryDc,bitmap);
        }
        catch
        {
            if (bitmap != 0) DeleteObject(bitmap);
            if (memoryDc != 0) DeleteDC(memoryDc);
            DestroyWindow(window);
            instance = null;
            throw;
        }
        finally { ReleaseDC(0,screen); }
        target = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(),Width,Height,Dpi);
        pixelBuffer = new Windows.Storage.Streams.Buffer(checked((uint)(bounds.Width * bounds.Height * 4)));
        ink.Changed += OnChanged;
        timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(16);
        timer.Tick += (_, _) => { RefreshInputRegion(); if (dirty) Render(); };
        timer.Start();
        Render();
        RefreshInputRegion();
        ShowWindow(window,4); // SW_SHOWNOACTIVATE
        Native.SetWindowPos(window,-1,bounds.X,bounds.Y,bounds.Width,bounds.Height,0x0010);
    }

    private void OnChanged() => dirty = true;

    private void Render()
    {
        if (disposed) return;
        using (var session = target.CreateDrawingSession()) ink.Draw(session,true,true,true);
        // Reuse a native buffer rather than allocate a full-screen managed byte[] per pen frame.
        target.GetPixelBytes(pixelBuffer);
        CopyBuffer(pixelBuffer, pixels);
        var destination = new Point {X=bounds.X,Y=bounds.Y};
        var source = new Point();
        var size = new Size {Width=bounds.Width,Height=bounds.Height};
        var blend = new Blend {SourceConstantAlpha=255,AlphaFormat=1};
        if (!UpdateLayeredWindow(window,0,ref destination,ref size,memoryDc,ref source,0,ref blend,2))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        dirty = false;
    }

    private static void CopyBuffer(Windows.Storage.Streams.IBuffer buffer, nint destination)
    {
        var abi = WinRT.MarshalInterface<Windows.Storage.Streams.IBuffer>.FromManaged(buffer);
        nint access = 0;
        try
        {
            var id = new Guid("905A0FEF-BC53-11DF-8C49-001E4FC686DA"); // IBufferByteAccess
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(abi, in id, out access));
            var method = (delegate* unmanaged[Stdcall]<nint, byte**, int>)(*(nint**)access)[3];
            byte* source = null;
            Marshal.ThrowExceptionForHR(method(access, &source));
            System.Buffer.MemoryCopy(source, (void*)destination, buffer.Length, buffer.Length);
        }
        finally
        {
            if (access != 0) Marshal.Release(access);
            Marshal.Release(abi);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WindowProcedure(nint hwnd,uint message,nint wParam,nint lParam)
    {
        try
        {
            var self = instance;
            if (self is not null && self.window == hwnd && !self.disposed)
            {
                if (message is 0x007b or 0x0312) // context menu / registered hotkey
                {
                    self.ShowContextMenu();
                    return 0;
                }
                if (message == 0x0084) return self.passThrough ? -1 : 1; // WM_NCHITTEST
                if (message == 0x0020 && (lParam & 0xffff) == 1 && !self.passThrough) // WM_SETCURSOR over the board
                {
                    nint cursor = BoardCursors.Handle(self.ink, self.scale);
                    if (cursor != 0) { SetCursor(cursor); return 1; }
                }
                if (message is 0x0246 or 0x0245 or 0x0247) // WM_POINTERDOWN / UPDATE / UP
                {
                    if (message == 0x0247 && self.longPressReady)
                    {
                        self.longPressReady = false;
                        DispatcherQueue.GetForCurrentThread().TryEnqueue(self.RequestPalette);
                        return 0;
                    }
                    uint id = (uint)(wParam & 0xffff);
                    if (GetPointerInfo(id,out var info))
                    {
                        var point = new Vector2((info.Pixel.X-self.bounds.X)/self.scale,(info.Pixel.Y-self.bounds.Y)/self.scale);
                        if (self.IsProtected(info.Pixel.X,info.Pixel.Y)) { self.CancelInput(); return 0; }
                        // A lost "up" (the pen lifted where the window did not hear it) must not leave a stroke
                        // open: the next hover or touch would draw a long line from where it was left.
                        if (message == 0x0246 && self.drawing && (!GetPointerInfo(self.activePointer,out var held) || (held.Flags & PointerInContact) == 0))
                            self.CancelInput();
                        if (message == 0x0246 && !self.drawing)
                        {
                            self.activePointer = id;
                            self.drawing = true;
                            // WinUI enables mouse-in-pointer: mice can arrive as PT_MOUSE,
                            // rather than legacy WM_LBUTTONDOWN messages.
                            self.pendingTouch = self.ink.TouchHold && info.Type is 2 or 4;
                            self.touchStart = point;
                            // A palm (a wide touch, where the panel reports its size) erases as wide as it is.
                            if (info.Type == 2 && self.PalmSize(id) is float palm)
                            {
                                self.ink.StartPalm(palm);
                                self.pendingTouch = false;
                            }
                            if (self.pendingTouch) self.holdTimer!.Start();
                            else self.ink.Begin(point);
                        }
                        else if (self.drawing && self.activePointer == id && message == 0x0245 && (info.Flags & PointerInContact) == 0)
                        {
                            // Lifted (now only hovering) without an "up": finish the stroke here, draw nothing more.
                            if (self.pendingTouch) { self.holdTimer!.Stop(); self.ink.Begin(self.touchStart); }
                            self.CancelInput();
                        }
                        else if (self.drawing && self.activePointer == id)
                        {
                            if (self.pendingTouch && (message == 0x0247 || Vector2.Distance(point,self.touchStart)>10))
                            {
                                self.pendingTouch = false;
                                self.holdTimer!.Stop();
                                self.ink.Begin(self.touchStart);
                            }
                            if (self.ink.PalmActive && self.PalmSize(id) is float wider && wider > self.ink.EraserSize) self.ink.EraserSize = Math.Min(wider, BoardInk.MaxPalm);
                            if (!self.pendingTouch) self.ink.Move(point);
                            if (message == 0x0247) { self.ink.End(); self.ink.StopPalm(); self.drawing = false; }
                        }
                        return 0;
                    }
                }
                // Mouse input is promoted separately when EnableMouseInPointer is off.
                if (message is 0x0201 or 0x0200 or 0x0202)
                {
                    if (message == 0x0202 && self.longPressReady)
                    {
                        self.longPressReady = false;
                        ReleaseCapture();
                        DispatcherQueue.GetForCurrentThread().TryEnqueue(self.RequestPalette);
                        return 0;
                    }
                    var point = new Vector2((short)(lParam & 0xffff)/self.scale,(short)((lParam>>16)&0xffff)/self.scale);
                    if (self.IsProtected(self.bounds.X+(int)(point.X*self.scale),self.bounds.Y+(int)(point.Y*self.scale)))
                    { self.CancelInput(); ReleaseCapture(); return 0; }
                    if (message == 0x0201)
                    {
                        self.drawing = self.pendingTouch = true;
                        self.touchStart = point;
                        SetCapture(hwnd);
                        self.holdTimer!.Start();
                    }
                    else if (self.drawing)
                    {
                        if (self.pendingTouch && (message == 0x0202 || Vector2.Distance(point,self.touchStart)>10))
                        {
                            self.pendingTouch = false;
                            self.holdTimer!.Stop();
                            self.ink.Begin(self.touchStart);
                        }
                        if (!self.pendingTouch) self.ink.Move(point);
                        if (message == 0x0202) { self.drawing = false; self.ink.End(); ReleaseCapture(); }
                    }
                    return 0;
                }
                if (message == 0x0215 || message == 0x024c)
                {
                    self.CancelInput();
                }
            }
        }
        catch (Exception error) { CrashLog.Append(Guid.Empty,"Overlay input",error.ToString()); }
        return DefWindowProcW(hwnd,message,wParam,lParam);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        holdTimer?.Stop();
        if (hotkeyRegistered) UnregisterHotKey(window,1);
        ink.Changed -= OnChanged;
        ink.End();
        target.Dispose();
        SelectObject(memoryDc,oldBitmap);
        DeleteObject(bitmap);
        DeleteDC(memoryDc);
        DestroyWindow(window);
        if (ReferenceEquals(instance,this)) instance = null;
    }

    [LibraryImport("user32.dll")] private static partial nint SetCursor(nint cursor);
    [StructLayout(LayoutKind.Sequential)] private struct Point {public int X,Y;}
    [StructLayout(LayoutKind.Sequential)] private struct Size {public int Width,Height;}
    [StructLayout(LayoutKind.Sequential,Pack=1)] private struct Blend {public byte BlendOp,BlendFlags,SourceConstantAlpha,AlphaFormat;}
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        public uint Size; public int Width,Height; public ushort Planes,BitCount;
        public uint Compression,SizeImage; public int XPelsPerMeter,YPelsPerMeter;
        public uint ClrUsed,ClrImportant,Mask1,Mask2,Mask3;
    }
    [StructLayout(LayoutKind.Sequential)] private struct WindowClass
    {
        public uint Size,Style;
        public delegate* unmanaged[Stdcall]<nint,uint,nint,nint,nint> Procedure;
        public int ClassExtra,WindowExtra;
        public nint Instance,Icon,Cursor,Background;
        public char* Menu;
        public char* Name;
        public nint SmallIcon;
    }
    /// <summary>The touch's contact size in DIPs if it is a palm, else null.</summary>
    private float? PalmSize(uint id)
    {
        if (!GetPointerTouchInfo(id, out var touch) || (touch.TouchMask & 1) == 0) return null; // TOUCH_MASK_CONTACTAREA
        var contact = new Windows.Foundation.Rect(0, 0, (touch.Contact.Right - touch.Contact.Left) / scale, (touch.Contact.Bottom - touch.Contact.Top) / scale);
        return ink.IsPalm(contact, out float size) ? size : null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct PointerTouchInfo
    {
        public PointerInfo Info;
        public uint TouchFlags, TouchMask;
        public WindowRect Contact, ContactRaw;
        public uint Orientation, Pressure;
    }
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool GetPointerTouchInfo(uint id,out PointerTouchInfo info);
    private const uint PointerInContact = 0x4; // POINTER_FLAG_INCONTACT
    [StructLayout(LayoutKind.Sequential)] private struct PointerInfo
    {
        public uint Type,Id,FrameId,Flags;
        public nint Source,Target;
        public Point Pixel,Himetric,RawPixel,RawHimetric;
        public uint Time,HistoryCount;
        public int InputData;
        public uint Keys;
        public ulong PerformanceCount;
        public uint ButtonChange;
    }
    [LibraryImport("kernel32.dll",StringMarshalling=StringMarshalling.Utf16)] private static partial nint GetModuleHandleW(string? name);
    [LibraryImport("user32.dll",SetLastError=true)] private static partial ushort RegisterClassExW(WindowClass* value);
    [LibraryImport("user32.dll",StringMarshalling=StringMarshalling.Utf16,SetLastError=true)] private static partial nint CreateWindowExW(uint exStyle,string className,string name,uint style,int x,int y,int w,int h,nint parent,nint menu,nint module,nint data);
    [LibraryImport("user32.dll")] private static partial nint DefWindowProcW(nint hwnd,uint msg,nint wParam,nint lParam);
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint hwnd);
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint hwnd,int command);
    [LibraryImport("user32.dll")] private static partial uint GetDpiForWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd,nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateDIBSection(nint dc,ref BitmapInfo info,uint usage,out nint bits,nint section,uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc,nint value);
    [LibraryImport("gdi32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint value);
    [LibraryImport("gdi32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
    [LibraryImport("user32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool UpdateLayeredWindow(nint hwnd,nint dc,ref Point destination,ref Size size,nint sourceDc,ref Point source,uint colorKey,ref Blend blend,uint flags);
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool GetPointerInfo(uint id,out PointerInfo info);
    [LibraryImport("user32.dll")] private static partial nint SetCapture(nint hwnd);
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool ReleaseCapture();
}
