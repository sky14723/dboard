using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class DBoardWindowProbe
{
    private delegate bool Callback(IntPtr hwnd,IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Callback callback,IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd,StringBuilder text,int count);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool PostMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    public static IntPtr Find(int pid,string[] names)
    {
        IntPtr found=IntPtr.Zero;
        EnumWindows((hwnd,data) =>
        {
            uint owner;
            GetWindowThreadProcessId(hwnd,out owner);
            if (owner!=(uint)pid || !IsWindowVisible(hwnd)) return true;
            var text=new StringBuilder(512);
            GetWindowText(hwnd,text,text.Capacity);
            foreach(var name in names)
                if(text.ToString().Contains(name)) { found=hwnd; return false; }
            return true;
        },IntPtr.Zero);
        return found;
    }
    public static string[] Describe(int pid)
    {
        var windows=new List<string>();
        EnumWindows((hwnd,data) =>
        {
            uint owner;
            GetWindowThreadProcessId(hwnd,out owner);
            if(owner!=(uint)pid) return true;
            var text=new StringBuilder(512);
            GetWindowText(hwnd,text,text.Capacity);
            var className=new StringBuilder(256);GetClassName(hwnd,className,className.Capacity);
            MenuRect area;GetWindowRect(hwnd,out area);
            windows.Add(pid+" hwnd="+hwnd+" class="+className+" visible="+IsWindowVisible(hwnd)+" rect="+area.Left+","+area.Top+","+area.Right+","+area.Bottom+" title="+text);
            if(IsWindowVisible(hwnd) && className.ToString()=="#32770") EnumChildWindows(hwnd,(child,unused)=>
            {
                var childClass=new StringBuilder(256);GetClassName(child,childClass,childClass.Capacity);
                windows.Add("  child="+child+" class="+childClass+" id="+GetDlgCtrlID(child));return true;
            },IntPtr.Zero);
            return true;
        },IntPtr.Zero);
        return windows.ToArray();
    }
    /// <summary>Presses a message box button: 6 = Yes, 7 = No.</summary>
    public static bool Answer(IntPtr hwnd,int button) => PostMessage(hwnd,0x0111,new IntPtr(button),IntPtr.Zero);
    public static bool Close(IntPtr hwnd) => PostMessage(hwnd,0x0010,IntPtr.Zero,IntPtr.Zero);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd,StringBuilder name,int size);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key,byte scan,uint flags,UIntPtr extra);
    public static IntPtr FindClass(int pid,string name)
    {
        IntPtr found=IntPtr.Zero;
        EnumWindows((hwnd,data) =>
        {
            uint owner; GetWindowThreadProcessId(hwnd,out owner);
            var value=new StringBuilder(256); GetClassName(hwnd,value,value.Capacity);
            if(owner==(uint)pid && IsWindowVisible(hwnd) && value.ToString()==name) { found=hwnd; return false; }
            return true;
        },IntPtr.Zero);
        return found;
    }
    public static IntPtr FindPalettePopup(int pid)
    {
        IntPtr found=IntPtr.Zero;
        EnumWindows((hwnd,data)=>
        {
            uint owner; GetWindowThreadProcessId(hwnd,out owner);
            var name=new StringBuilder(256);GetClassName(hwnd,name,name.Capacity);
            MenuRect rect;
            if(owner==(uint)pid && IsWindowVisible(hwnd) && name.ToString().Contains("PopupWindow") && GetWindowRect(hwnd,out rect)
                && rect.Right-rect.Left>400 && rect.Bottom-rect.Top>=60 && rect.Bottom-rect.Top<200) {found=hwnd;return false;}
            return true;
        },IntPtr.Zero);
        return found;
    }
    public static void ClosePalette(int pid)
    {
        System.Threading.Thread.Sleep(300);
        var popup=FindPalettePopup(pid);
        MenuRect rect;
        if(popup==IntPtr.Zero || !GetWindowRect(popup,out rect)) throw new InvalidOperationException("Drawing palette missing.");
        int x=rect.Right-50,y=(rect.Top+rect.Bottom)/2;
        var deadline=DateTime.UtcNow.AddSeconds(3);
        IntPtr hit;
        while((hit=WindowFromPoint(new ScreenPoint {X=x,Y=y}))!=popup && GetAncestor(hit,2)!=popup && DateTime.UtcNow<deadline)
            System.Threading.Thread.Sleep(20);
        if(hit!=popup && GetAncestor(hit,2)!=popup) throw new InvalidOperationException("The palette close button is covered by another window.");
        Console.WriteLine("Palette close: rect="+rect.Left+","+rect.Top+","+rect.Right+","+rect.Bottom+" hit="+hit);
        SetCursorPos(x,y);
        mouse_event(2,0,0,0,UIntPtr.Zero);mouse_event(4,0,0,0,UIntPtr.Zero);
    }
    public static int[] PaletteBounds(int pid)
    {
        MenuRect rect;var popup=FindPalettePopup(pid);
        return popup!=IntPtr.Zero && GetWindowRect(popup,out rect)?new[]{rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top}:null;
    }
    public static void ToggleTransparent(IntPtr hwnd)
    {
        SetForegroundWindow(hwnd);
        keybd_event(0x11,0,0,UIntPtr.Zero); keybd_event(0x10,0,0,UIntPtr.Zero);
        keybd_event(0x7a,0,0,UIntPtr.Zero); keybd_event(0x7a,0,2,UIntPtr.Zero);
        keybd_event(0x10,0,2,UIntPtr.Zero); keybd_event(0x11,0,2,UIntPtr.Zero);
    }
    public static void ContextMenu(IntPtr hwnd) => PostMessage(hwnd,0x007b,hwnd,new IntPtr(-1));
    [StructLayout(LayoutKind.Sequential)] private struct MenuRect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool GetMenuItemRect(IntPtr owner,IntPtr menu,uint index,out MenuRect rect);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags,uint x,uint y,uint data,UIntPtr extra);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out MenuRect rect);
    [StructLayout(LayoutKind.Sequential)] private struct ScreenPoint {public int X,Y;}
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(ScreenPoint point);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd,out MenuRect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd,ref ScreenPoint point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
    public static int WindowHeight(IntPtr window)
    {
        MenuRect rect;
        return GetWindowRect(window,out rect) ? rect.Bottom-rect.Top : -1;
    }
    /// <summary>Drags the floating toolbar by its grip (left edge) and returns how far it moved.</summary>
    public static string LastDrag="";
    public static int DragByGrip(IntPtr window,int dx,int dy)
    {
        MenuRect before,after;
        if(!GetWindowRect(window,out before)) return 0;
        // The grip is the first 28 px of the client area (the window rect also holds invisible borders).
        MenuRect client; GetClientRect(window,out client);
        var origin=new ScreenPoint(); ClientToScreen(window,ref origin);
        int x=origin.X+14,y=origin.Y+(client.Bottom-client.Top)/2;
        var under=WindowFromPoint(new ScreenPoint {X=x,Y=y});
        var underClass=new StringBuilder(256); GetClassName(under,underClass,underClass.Capacity);
        SetForegroundWindow(window);
        SetCursorPos(x,y);
        System.Threading.Thread.Sleep(150);
        mouse_event(2,0,0,0,UIntPtr.Zero);
        for(int i=1;i<=10;i++) { SetCursorPos(x+dx*i/10,y+dy*i/10); mouse_event(1,0,0,0,UIntPtr.Zero); System.Threading.Thread.Sleep(30); }
        mouse_event(4,0,0,0,UIntPtr.Zero);
        System.Threading.Thread.Sleep(300);
        GetWindowRect(window,out after);
        LastDrag="before "+before.Left+","+before.Top+","+before.Right+","+before.Bottom+" after "+after.Left+","+after.Top+","+after.Right+","+after.Bottom+" grip "+x+","+y+" client "+client.Right+"x"+client.Bottom+" under "+underClass+(under==window||GetAncestor(under,2)==window?" (toolbar)":" (other)");
        return (after.Left-before.Left)+(after.Top-before.Top);
    }
    public static bool ToolbarReceivesInput(IntPtr toolbar)
    {
        MenuRect rect;
        if(!GetWindowRect(toolbar,out rect)) return false;
        var hit=WindowFromPoint(new ScreenPoint {X=(rect.Left+rect.Right)/2,Y=rect.Top+55});
        return hit==toolbar || GetAncestor(hit,2)==toolbar;
    }
    public static void HoldOnOverlay(IntPtr overlay,IntPtr toolbar)
    {
        MenuRect area,tools;
        if(!GetWindowRect(overlay,out area) || !GetWindowRect(toolbar,out tools)) throw new InvalidOperationException("Missing overlay window.");
        int x=area.Left+80,y=area.Bottom-80;
        if(x>=tools.Left && x<tools.Right && y>=tools.Top && y<tools.Bottom) y=area.Top+80;
        SetForegroundWindow(overlay);
        SetCursorPos(x,y);
        var deadline=DateTime.UtcNow.AddSeconds(3);
        while(WindowFromPoint(new ScreenPoint {X=x,Y=y})!=overlay && DateTime.UtcNow<deadline)
            System.Threading.Thread.Sleep(20);
        if(WindowFromPoint(new ScreenPoint {X=x,Y=y})!=overlay)
            throw new InvalidOperationException("The hold point is not an ink input region.");
        mouse_event(2,0,0,0,UIntPtr.Zero);
        System.Threading.Thread.Sleep(850);
        mouse_event(4,0,0,0,UIntPtr.Zero);
    }
    public static void SelectMenu(int pid,bool last)
        => SelectMenuItem(pid,last?-1:0);
    public static void SelectMenuItem(int pid,int index)
    {
        var popup=FindClass(pid,"#32768");
        var menu=SendMessage(popup,0x01e1,IntPtr.Zero,IntPtr.Zero); // MN_GETHMENU
        int count=GetMenuItemCount(menu);
        MenuRect rect;
        if(count<=0 || !GetMenuItemRect(IntPtr.Zero,menu,index<0?(uint)(count-1):(uint)index,out rect))
            throw new InvalidOperationException("Could not locate the native popup menu item.");
        SetCursorPos((rect.Left+rect.Right)/2,(rect.Top+rect.Bottom)/2);
        mouse_event(2,0,0,0,UIntPtr.Zero); mouse_event(4,0,0,0,UIntPtr.Zero);
    }
    public static void Key(IntPtr hwnd,byte key,bool control=false,bool shift=false)
    {
        SetForegroundWindow(hwnd);
        // Let the native picker finish returning activation/focus to its WinUI owner.
        System.Threading.Thread.Sleep(150);
        if(control) keybd_event(0x11,0,0,UIntPtr.Zero);
        if(shift) keybd_event(0x10,0,0,UIntPtr.Zero);
        keybd_event(key,0,0,UIntPtr.Zero);keybd_event(key,0,2,UIntPtr.Zero);
        if(shift) keybd_event(0x10,0,2,UIntPtr.Zero);
        if(control) keybd_event(0x11,0,2,UIntPtr.Zero);
    }
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent,Callback callback,IntPtr data);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="SendMessageW")]
    private static extern IntPtr SendText(IntPtr hwnd,uint message,IntPtr wParam,string text);
    [StructLayout(LayoutKind.Sequential)] private struct GuiThreadInfo
    {public int Size;public uint Flags;public IntPtr Active,Focus,Capture,MenuOwner,MoveSize,Caret;public MenuRect CaretRect;}
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread,ref GuiThreadInfo info);
    public static bool EnterFile(int pid,string path)
    {
        var dialog=FindClass(pid,"#32770");
        if(dialog==IntPtr.Zero) return false;
        SetForegroundWindow(dialog);
        keybd_event(0x12,0,0,UIntPtr.Zero);keybd_event(0x4e,0,0,UIntPtr.Zero);keybd_event(0x4e,0,2,UIntPtr.Zero);keybd_event(0x12,0,2,UIntPtr.Zero);
        System.Threading.Thread.Sleep(100);
        uint owner;
        var info=new GuiThreadInfo {Size=Marshal.SizeOf(typeof(GuiThreadInfo))};
        IntPtr edit=IntPtr.Zero;
        if(GetGUIThreadInfo(GetWindowThreadProcessId(dialog,out owner),ref info))
        {
            var name=new StringBuilder(256);GetClassName(info.Focus,name,name.Capacity);
            if(name.ToString().IndexOf("Edit",StringComparison.OrdinalIgnoreCase)>=0) edit=info.Focus;
        }
        if(edit==IntPtr.Zero) return false;
        Key(dialog,0x41,true);
        var input=new List<NativeInput>();
        foreach(char character in path)
        {
            input.Add(new NativeInput {Type=1,Data=new InputData {Keyboard=new KeyboardInput {Scan=character,Flags=4}}});
            input.Add(new NativeInput {Type=1,Data=new InputData {Keyboard=new KeyboardInput {Scan=character,Flags=6}}});
        }
        if(SendInput((uint)input.Count,input.ToArray(),Marshal.SizeOf(typeof(NativeInput)))!=input.Count)
            throw new InvalidOperationException("Could not type the native picker filename.");
        Key(dialog,0x0d);
        return true;
    }
    [StructLayout(LayoutKind.Sequential)] private struct KeyboardInput {public ushort Key,Scan;public uint Flags,Time;public UIntPtr Extra;}
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput {public int X,Y;public uint Data,Flags,Time;public UIntPtr Extra;}
    [StructLayout(LayoutKind.Explicit)] private struct InputData {[FieldOffset(0)]public KeyboardInput Keyboard;[FieldOffset(0)]public MouseInput Mouse;}
    [StructLayout(LayoutKind.Sequential)] private struct NativeInput {public uint Type;public InputData Data;}
    [DllImport("user32.dll")] private static extern uint SendInput(uint count,NativeInput[] inputs,int size);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo {public int Size;public MenuRect Monitor,Work;public uint Flags;}
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd,int index);
    public static bool IsTopMost(IntPtr hwnd) => (GetWindowLong(hwnd,-20) & 0x8) != 0;
    public static bool IsFullScreen(IntPtr hwnd)
    {
        MenuRect rect;
        var info=new MonitorInfo {Size=Marshal.SizeOf(typeof(MonitorInfo))};
        if(!GetWindowRect(hwnd,out rect) || !GetMonitorInfo(MonitorFromWindow(hwnd,2),ref info)) return false;
        return rect.Left<=info.Monitor.Left && rect.Top<=info.Monitor.Top && rect.Right>=info.Monitor.Right && rect.Bottom>=info.Monitor.Bottom;
    }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    public static bool MoveAndResizeBoard(IntPtr hwnd)
    {
        SetForegroundWindow(hwnd);
        if(!SetWindowPos(hwnd,IntPtr.Zero,40,40,860,620,0x0004)) return false;
        System.Threading.Thread.Sleep(100);
        MenuRect before;if(!GetWindowRect(hwnd,out before)) return false;
        SetCursorPos(before.Left+200,before.Top+20);
        mouse_event(2,0,0,0,UIntPtr.Zero);
        for(int i=1;i<=12;i++) {SetCursorPos(before.Left+200+i*5,before.Top+20+i*3);System.Threading.Thread.Sleep(16);}
        mouse_event(4,0,0,0,UIntPtr.Zero);
        System.Threading.Thread.Sleep(100);
        MenuRect after;if(!GetWindowRect(hwnd,out after)) return false;
        return after.Left>before.Left+20 && after.Top>before.Top+10 && after.Right-after.Left==860 && after.Bottom-after.Top==620;
    }
    public static void ResizeBoard(IntPtr hwnd,int width,int height) => SetWindowPos(hwnd,IntPtr.Zero,40,40,width,height,0x0004);
    public static void DrawAlongRuler(IntPtr hwnd)
    {
        SetForegroundWindow(hwnd);System.Threading.Thread.Sleep(150);
        MenuRect rect;if(!GetWindowRect(hwnd,out rect)) throw new InvalidOperationException("Board missing.");
        // Locate the rendered ruler, rather than assuming the outer HWND and
        // the Win2D canvas have identical client bounds.
        int center=(rect.Left+rect.Right)/2,top=-1,first=-1;
        var dc=GetDC(IntPtr.Zero);
        try
        {
            for(int scan=rect.Top+(rect.Bottom-rect.Top)*4/10;scan<rect.Bottom-40;scan++)
            {
                uint pixel=GetPixel(dc,center+87,scan);uint r=pixel&255,g=(pixel>>8)&255,b=(pixel>>16)&255;
                bool cyan=r>50 && g>r+5 && b>r+5;
                if(cyan && first<0) first=scan;
                if(!cyan && first>=0) {if(scan-first>=40) {top=first;break;} first=-1;}
            }
        }
        finally {ReleaseDC(IntPtr.Zero,dc);}
        if(top<0) throw new InvalidOperationException("The ruler was not rendered at the input surface.");
        int x=center-140,y=top-6;
        Console.WriteLine("Ruler drawing edge: "+x+","+y);
        SetCursorPos(x,y);mouse_event(2,0,0,0,UIntPtr.Zero);
        for(int i=1;i<=20;i++)
        {
            int px=x+i*12,py=y+(int)(Math.Sin(i)*4);
            mouse_event(0x8001,(uint)(px*65535/(GetSystemMetrics(0)-1)),(uint)(py*65535/(GetSystemMetrics(1)-1)),0,UIntPtr.Zero);
            System.Threading.Thread.Sleep(24);
        }
        mouse_event(4,0,0,0,UIntPtr.Zero);
    }
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    public static bool HasPopup(int pid)
    {
        bool found=false;
        EnumWindows((hwnd,data)=>{uint owner;GetWindowThreadProcessId(hwnd,out owner);var name=new StringBuilder(256);GetClassName(hwnd,name,name.Capacity);
            if(owner==(uint)pid && IsWindowVisible(hwnd) && name.ToString().Contains("PopupWindow")) {found=true;return false;}return true;},IntPtr.Zero);
        return found;
    }
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc,int x,int y);
    public static int[] WindowRect(IntPtr hwnd)
    {
        MenuRect rect;if(!GetWindowRect(hwnd,out rect)) return new int[0];
        return new[]{rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top};
    }
    public static bool HasRedPicture(IntPtr hwnd)
    {
        MenuRect rect;if(!GetWindowRect(hwnd,out rect)) return false;
        var dc=GetDC(IntPtr.Zero);
        try {return (GetPixel(dc,(rect.Left+rect.Right)/2,(rect.Top+rect.Bottom)/2)&0xffffff)==0x0000ff;}
        finally {ReleaseDC(IntPtr.Zero,dc);}
    }
    public static bool HasGradientShape(IntPtr hwnd)
    {
        MenuRect rect;if(!GetWindowRect(hwnd,out rect)) return false;
        var dc=GetDC(IntPtr.Zero);
        try {var c=GetPixel(dc,rect.Left+100,rect.Top+220);return (c&0xff)>10 && ((c>>16)&0xff)>10;}
        finally {ReleaseDC(IntPtr.Zero,dc);}
    }
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetExitCodeProcess(IntPtr process,out uint code);
    public static uint ExitCode(IntPtr process)
    {
        uint code;
        if(!GetExitCodeProcess(process,out code)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return code;
    }
}
