param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$Results
)

$ErrorActionPreference = 'Stop'
$exePath = (Resolve-Path -LiteralPath $Exe).ProviderPath
$resultPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Results)
if (Test-Path -LiteralPath $resultPath) { throw 'Use a new results directory.' }
New-Item -ItemType Directory -Path $resultPath | Out-Null

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public static class ScreenshotAnswerNotchFixture
{
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct Startup
    {
        public int cb;
        public string reserved, desktop, title;
        public uint x, y, xSize, ySize, xChars, yChars, fill, flags;
        public short show, reservedLength;
        public IntPtr reservedBuffer, stdin, stdout, stderr;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Process
    {
        public IntPtr handle, thread;
        public uint processId, threadId;
    }

    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr devMode, uint flags, uint access, IntPtr attributes);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr handle);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool CreateProcess(string exe, StringBuilder cmd, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string cwd, ref Startup startup, out Process process);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr handle, out int code);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr handle, uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    public static int Run(string exe, string results)
    {
        string name="NabyScapeFixture"+Guid.NewGuid().ToString("N");
        IntPtr desktop=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x01ff,IntPtr.Zero);
        if(desktop==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var startup=new Startup{cb=Marshal.SizeOf(typeof(Startup)),desktop=name};
            var command=new StringBuilder("\""+exe+"\" --background --isolated-diagnostics --screenshot-answer-notch-only --diagnostics \""+results+"\"");
            Process process;
            if(!CreateProcess(exe,command,IntPtr.Zero,IntPtr.Zero,false,0,IntPtr.Zero,Path.GetDirectoryName(exe),ref startup,out process))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if(WaitForSingleObject(process.handle,75000)!=0)
                {
                    TerminateProcess(process.handle,1);
                    WaitForSingleObject(process.handle,5000);
                    throw new TimeoutException("Isolated notch fixture did not exit.");
                }
                int code;
                if(!GetExitCodeProcess(process.handle,out code))throw new InvalidOperationException("Missing fixture exit code.");
                return code;
            }
            finally { CloseHandle(process.thread);CloseHandle(process.handle); }
        }
        finally { CloseDesktop(desktop); }
    }
}
'@

$exitCode = [ScreenshotAnswerNotchFixture]::Run($exePath, $resultPath)
$report = Get-Content -LiteralPath (Join-Path $resultPath 'integration-report.txt')
$report
if ($exitCode -ne 0 -or $report -notcontains 'RESULT: 0 failures') { throw "Notch fixture failed (exit $exitCode)." }
