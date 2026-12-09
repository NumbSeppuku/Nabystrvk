using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace NabyScape;

internal sealed record ScreenshotDisplay(IntPtr Handle,string Key,string Name,int X,int Y,int Width,int Height,bool Primary)
{
    public string Label=>FormattableString.Invariant($"{Name.Replace(@"\\.\DISPLAY","Display ",StringComparison.OrdinalIgnoreCase)} · {Width} × {Height}{(Primary?" · main display":"")}");
}

internal static class ScreenshotDisplays
{
    internal static string Fingerprint(IEnumerable<ScreenshotDisplay> displays)
        =>Hash(string.Join('\n',displays.OrderBy(d=>d.Name,StringComparer.Ordinal).Select(d=>
            FormattableString.Invariant($"{d.Name}|{d.Key}|{d.X}|{d.Y}|{d.Width}|{d.Height}|{d.Primary}"))));

    internal static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static ScreenshotDisplay[] Read()
    {
        var displays=new List<ScreenshotDisplay>();
        if(!EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,(handle,_,_,_)=>{
            var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
            if(!GetMonitorInfo(handle,ref info))return false;
            string? interfaceId=null;
            for(uint i=0;i<32;i++)
            {
                var device=new DisplayDevice{Size=Marshal.SizeOf<DisplayDevice>()};
                if(!EnumDisplayDevices(info.Device,i,ref device,1))break;
                if((device.Flags&1)==0)continue;
                if(interfaceId!=null || string.IsNullOrWhiteSpace(device.Id))return false;
                interfaceId=device.Id;
            }
            if(interfaceId==null)return false;
            var bounds=info.Bounds;
            displays.Add(new(handle,Hash(interfaceId),info.Device,bounds.Left,bounds.Top,bounds.Right-bounds.Left,bounds.Bottom-bounds.Top,(info.Flags&1)!=0));
            return true;
        },IntPtr.Zero))throw new Win32Exception();
        return displays.OrderBy(d=>d.Name,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static bool ActiveDesktop()
    {
        if(!WTSQuerySessionInformation(IntPtr.Zero,-1,8,out var session,out var length))return false;
        try{if(length<sizeof(int) || Marshal.ReadInt32(session)!=0)return false;}
        finally{WTSFreeMemory(session);}
        var input=OpenInputDesktop(0,false,1);
        if(input==IntPtr.Zero)return false;
        try
        {
            var current=GetThreadDesktop(GetCurrentThreadId());
            return IsDefault(input) && current!=IntPtr.Zero && IsDefault(current);
        }
        finally{CloseDesktop(input);}

        static bool IsDefault(IntPtr desktop)
        {
            var name=new StringBuilder(64);
            return GetUserObjectInformation(desktop,2,name,name.Capacity*sizeof(char),out _) &&
                string.Equals(name.ToString(),"Default",StringComparison.OrdinalIgnoreCase);
        }
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct MonitorInfo
    {
        internal int Size;
        internal Native.Rect Bounds,Work;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] internal string Device;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct DisplayDevice
    {
        internal int Size;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] internal string Description;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] internal string Id;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] internal string Key;
    }
    private delegate bool MonitorCallback(IntPtr monitor,IntPtr dc,IntPtr rect,IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc,IntPtr clip,MonitorCallback callback,IntPtr state);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool EnumDisplayDevices(string device,uint index,ref DisplayDevice info,uint flags);
    [DllImport("wtsapi32.dll",CharSet=CharSet.Unicode)] private static extern bool WTSQuerySessionInformation(IntPtr server,int id,int info,out IntPtr buffer,out int length);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr buffer);
    [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder name,int length,out int needed);
}
