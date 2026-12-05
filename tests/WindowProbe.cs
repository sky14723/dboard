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
    public static void ToggleTransparent(IntPtr hwnd)
    {
        SetForegroundWindow(hwnd);
        keybd_event(0x11,0,0,UIntPtr.Zero); keybd_event(0x10,0,0,UIntPtr.Zero);
        keybd_event(0x7a,0,0,UIntPtr.Zero); keybd_event(0x7a,0,2,UIntPtr.Zero);
        keybd_event(0x10,0,2,UIntPtr.Zero); keybd_event(0x11,0,2,UIntPtr.Zero);
    }
    public static void ContextMenu(IntPtr hwnd) => PostMessage(hwnd,0x007b,hwnd,new IntPtr(-1));
    public static void SelectMenu(bool last)
    {
        byte key=last?(byte)0x23:(byte)0x24;
        keybd_event(key,0,0,UIntPtr.Zero); keybd_event(key,0,2,UIntPtr.Zero);
        keybd_event(0x0d,0,0,UIntPtr.Zero); keybd_event(0x0d,0,2,UIntPtr.Zero);
    }
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetExitCodeProcess(IntPtr process,out uint code);
    public static uint ExitCode(IntPtr process)
    {
        uint code;
        if(!GetExitCodeProcess(process,out code)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return code;
    }
}
