# Takes pictures of the app with made-up content. The app runs on a desktop of its own that is never shown, so it
# cannot take the focus or cover anything.
# Example: scripts\screenshots.ps1 -Out C:\Temp\shots -Shots 'variables', 'network/ports|dark|480x800', 'hosts|light|1200x800|add'
param(
    [Parameter(Mandatory)] [string] $Out,
    [Parameter(Mandatory)] [string[]] $Shots, # page|light or dark|size|what to open
    [string] $Exe = "$PSScriptRoot\..\src\Wintools.App\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\Wintools.exe",
    [int] $Wait = 1200,
    [switch] $Real # Loads the real content of this PC to look for errors. Takes no pictures, since it can be private.
)
$ErrorActionPreference = 'Stop'
$Exe = (Resolve-Path $Exe).Path
New-Item -ItemType Directory -Force $Out | Out-Null
Add-Type -AssemblyName System.Drawing
if (-not ('HiddenDesktop' -as [type])) {
    $drawing = [Drawing.Bitmap].Assembly.Location, [Drawing.Rectangle].Assembly.Location, "$PSHOME\System.Private.Windows.Core.dll", "$PSHOME\System.Private.Windows.GdiPlus.dll" | Where-Object { Test-Path $_ }
    $basics = 'System.Runtime', 'System.Threading.Thread', 'System.Diagnostics.Process', 'System.ComponentModel.Primitives', 'Microsoft.Win32.Primitives', 'System.Runtime.InteropServices', 'System.Collections'
    Add-Type -ReferencedAssemblies ($basics + $drawing) -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class HiddenDesktop {
    const string Name = "WintoolsTest";
    static readonly IntPtr Desktop = CreateDesktop(Name, null, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);

    public static Process Start(string exe) {
        if (Desktop == IntPtr.Zero) throw new Win32Exception();
        var start = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = Name };
        ProcessInfo info;
        if (!CreateProcess(exe, null, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref start, out info)) throw new Win32Exception();
        CloseHandle(info.Thread);
        CloseHandle(info.Process);
        return Process.GetProcessById(info.ProcessId);
    }

    // A window can only be reached by a thread on the same desktop.
    public static bool Capture(int process, string file) {
        var done = false;
        var thread = new Thread(() => {
            if (!SetThreadDesktop(Desktop)) return;
            var window = IntPtr.Zero;
            EnumDesktopWindows(Desktop, (candidate, _) => {
                uint owner;
                GetWindowThreadProcessId(candidate, out owner);
                var title = new StringBuilder(50);
                GetWindowText(candidate, title, 50);
                if (owner != process || !IsWindowVisible(candidate) || title.ToString() != "Wintools") return true;
                window = candidate;
                return false;
            }, IntPtr.Zero);
            if (window == IntPtr.Zero) return;
            Rect all, visible;
            GetWindowRect(window, out all);
            if (DwmGetWindowAttribute(window, 9, out visible, 16) != 0) visible = all; // Without the invisible border for resizing.
            using (var bitmap = new Bitmap(all.Right - all.Left, all.Bottom - all.Top)) {
                using (var graphics = Graphics.FromImage(bitmap)) {
                    var target = graphics.GetHdc();
                    done = PrintWindow(window, target, 2);
                    graphics.ReleaseHdc(target);
                }
                using (var part = bitmap.Clone(new Rectangle(visible.Left - all.Left, visible.Top - all.Top, visible.Right - visible.Left, visible.Bottom - visible.Top), bitmap.PixelFormat))
                    part.Save(file);
            }
        });
        thread.Start();
        thread.Join();
        return done;
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr Process, Thread; public int ProcessId, ThreadId; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct StartupInfo {
        public int Size; public string Reserved, Desktop, Title; public int X, Y, Width, Height, Columns, Rows, Fill, Flags; public short Show, ReservedSize;
        public IntPtr ReservedData, Input, Output, Error;
    }
    delegate bool WindowCallback(IntPtr window, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, string device, IntPtr mode, int flags, uint access, IntPtr security);
    [DllImport("user32.dll")] static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern bool EnumDesktopWindows(IntPtr desktop, WindowCallback callback, IntPtr value);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr target, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect rect, int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(string exe, string command, IntPtr process, IntPtr thread, bool inherit, uint flags, IntPtr environment, string folder, ref StartupInfo start, out ProcessInfo info);
}
'@
}

foreach ($shot in $Shots) {
    $page, $theme, $size, $open = $shot.Split('|') + @($null, $null, $null) | Select-Object -First 4
    if (-not $theme) { $theme = 'light' }
    if (-not $size) { $size = '1200x800' }
    $name = (@($page.Replace('/', '-'), $theme, $size, $open) | Where-Object { $_ }) -join '_'
    $data = Join-Path ([IO.Path]::GetTempPath()) "wintools-shot-$([guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory $data | Out-Null
    @{ Theme = (Get-Culture).TextInfo.ToTitleCase($theme) } | ConvertTo-Json | Set-Content "$data\settings.json"

    # The app inherits these.
    $switches = @{ DATA = $data; DEMO = $Real ? '' : '1'; PAGE = $page; SIZE = $size; OPEN = "$open"; READY = "$data\ready.txt" }
    foreach ($key in $switches.Keys) { [Environment]::SetEnvironmentVariable("WINTOOLS_$key", $switches[$key]) }
    $process = [HiddenDesktop]::Start($Exe)
    try {
        $until = (Get-Date).AddSeconds(30)
        while (-not (Test-Path "$data\ready.txt") -and (Get-Date) -lt $until -and -not $process.HasExited) { Start-Sleep -Milliseconds 50 }
        $isReady = Test-Path "$data\ready.txt"
        Start-Sleep -Milliseconds $Wait
        $state = $process.HasExited ? 'CRASHED' : $isReady ? 'ok' : 'NEVER READY'
        if (-not $Real -and $state -ne 'CRASHED' -and -not [HiddenDesktop]::Capture($process.Id, "$Out\$name.png")) { $state = 'NO PICTURE' }
        "$name $state"
        if (Test-Path "$data\log.txt") { Get-Content "$data\log.txt" }
    }
    finally {
        if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
        foreach ($key in $switches.Keys) { [Environment]::SetEnvironmentVariable("WINTOOLS_$key", $null) }
        Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue
    }
}
