Add-Type -TypeDefinition @"
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
public static class BloodstrikeHiddenDesktop {
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct Startup {
        public int cb; public string reserved, desktop, title;
        public int x,y,xsize,ysize,xcount,ycount,fill,flags;
        public short show,reservedSize;
        public IntPtr data,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr process, thread; public int processId, threadId; }
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr devmode, int flags, int access, IntPtr attrs);
    [DllImport("user32.dll", SetLastError=true)] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool CreateProcess(string image, StringBuilder command, IntPtr pa, IntPtr ta,
        bool inherit, int flags, IntPtr env, string dir, ref Startup startup, out ProcessInfo pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    static readonly string Name = "BloodstrikeQA-" + Process.GetCurrentProcess().Id;
    static IntPtr desktop;
    public static void Open() {
        desktop = CreateDesktop(Name, IntPtr.Zero, IntPtr.Zero, 0, 0x0003, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateDesktop");
    }
    public static Process Start(ProcessStartInfo args) {
        if (desktop == IntPtr.Zero) throw new InvalidOperationException("No isolated desktop");
        var startup = new Startup { cb=Marshal.SizeOf<Startup>(), desktop=@"WinSta0\" + Name };
        var command = new StringBuilder().Append('"').Append(args.FileName).Append('"');
        foreach (string argument in args.ArgumentList) command.Append(" \"").Append(argument).Append('"');
        if (!CreateProcess(args.FileName, command, IntPtr.Zero, IntPtr.Zero, false, 0x08000000,
                           IntPtr.Zero,args.WorkingDirectory,ref startup,out var result))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcess");
        try { var process = Process.GetProcessById(result.processId); _ = process.Handle; return process; }
        finally { CloseHandle(result.thread); CloseHandle(result.process); }
    }
    public static void Close() { if (desktop != IntPtr.Zero) CloseDesktop(desktop); desktop = IntPtr.Zero; }
}
"@

