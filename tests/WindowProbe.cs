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
            windows.Add(pid+" hwnd="+hwnd+" visible="+IsWindowVisible(hwnd)+" title="+text);
            return true;
        },IntPtr.Zero);
        return windows.ToArray();
    }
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
            if(owner==(uint)pid && IsWindowVisible(hwnd) && name.ToString().Contains("PopupWindow")) {found=hwnd;return false;}
            return true;
        },IntPtr.Zero);
        return found;
    }
    public static void ClosePalette(int pid)
    {
        var popup=FindPalettePopup(pid);
        MenuRect rect;
        if(popup==IntPtr.Zero || !GetWindowRect(popup,out rect)) throw new InvalidOperationException("Drawing palette missing.");
        SetCursorPos(rect.Right-50,(rect.Top+rect.Bottom)/2);
        mouse_event(2,0,0,0,UIntPtr.Zero);mouse_event(4,0,0,0,UIntPtr.Zero);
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
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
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
    {
        var popup=FindClass(pid,"#32768");
        var menu=SendMessage(popup,0x01e1,IntPtr.Zero,IntPtr.Zero); // MN_GETHMENU
        int count=GetMenuItemCount(menu);
        MenuRect rect;
        if(count<=0 || !GetMenuItemRect(IntPtr.Zero,menu,last?(uint)(count-1):0,out rect))
            throw new InvalidOperationException("Could not locate the native popup menu item.");
        SetCursorPos((rect.Left+rect.Right)/2,(rect.Top+rect.Bottom)/2);
        mouse_event(2,0,0,0,UIntPtr.Zero); mouse_event(4,0,0,0,UIntPtr.Zero);
    }
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetExitCodeProcess(IntPtr process,out uint code);
    public static uint ExitCode(IntPtr process)
    {
        uint code;
        if(!GetExitCodeProcess(process,out code)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return code;
    }
}
