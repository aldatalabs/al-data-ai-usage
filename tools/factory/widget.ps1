<#
.SYNOPSIS
  Drives a running widget for QA through messages to its own windows: no real cursor, no global input.

.EXAMPLE
  widget.ps1 windows                       # the visible windows of the process -> JSON
  widget.ps1 shot qa-widget.png            # screenshot of the widget, or of the menu if it is open
  widget.ps1 menu -Keys Down,Down,Right -Shot qa-menu.png
                                           # open the menu as from the tray, press the keys, shoot, close
  widget.ps1 menu -Keys Down,Down,Right,Down,Right -KeepOpen
                                           # the same without the closing Escape
  widget.ps1 hide                          # a left click on the tray icon: hides or shows the widget
  widget.ps1 restart                       # only inside factory.ps1 run: start the test widget again, after a change
                                           # of config.json or cache.json in FACTORY_PROFILE (it reads them at start)

  The process is -ProcId, else the test widget (FACTORY_EXE, set by factory.ps1 run), else the only running widget.
  Stdout is one line of JSON. Exit 0 = ok, 1 = not ok.
#>
param(
    [Parameter(Position = 0, Mandatory = $true)]
    [ValidateSet('windows', 'shot', 'menu', 'hide', 'restart')]
    [string]$Cmd,
    [Parameter(Position = 1)][string]$Shot,
    [string[]]$Keys = @(),
    [switch]$KeepOpen,
    [int]$ProcId = 0
)

$ErrorActionPreference = 'Stop'

function Write-Result($obj, [bool]$Ok) {
    Write-Output ($obj | ConvertTo-Json -Depth 5 -Compress)
    if ($Ok) { exit 0 } else { exit 1 }
}

Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class FactoryWin {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    public class Win { public IntPtr Handle; public string Class, Title; public bool Visible, NoActivate; public Rect Box; }
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr h, int i);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
    // Physical pixels on any monitor; the context belongs to the thread, so every call sets it.
    public static void Dpi() { SetThreadDpiAwarenessContext(new IntPtr(-4)); }
    public static List<Win> Of(uint pid) {
        Dpi();
        var all = new List<Win>();
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p != pid) return true;
            var c = new StringBuilder(256); GetClassNameW(h, c, 256);
            var t = new StringBuilder(256); GetWindowTextW(h, t, 256);
            Rect r; GetWindowRect(h, out r);
            all.Add(new Win { Handle = h, Class = c.ToString(), Title = t.ToString(), Visible = IsWindowVisible(h),
                              NoActivate = (GetWindowLongW(h, -20) & 0x08000000) != 0, Box = r });
            return true;
        }, IntPtr.Zero);
        return all;
    }
}
'@

if ($Cmd -eq 'restart') {
    if (-not $env:FACTORY_EXE -or -not $env:FACTORY_PROFILE) { Write-Result @{ ok = $false; error = 'restart works only inside factory.ps1 run' } $false }
    Get-Process -Name 'al-data-ai-usage' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $env:FACTORY_EXE } | Stop-Process -Force -Confirm:$false
    Start-Sleep -Milliseconds 500
    # the same throwaway profile; through the shell, so the widget does not inherit this script's output pipe
    $env:LOCALAPPDATA = Split-Path $env:FACTORY_PROFILE -Parent
    $env:USERPROFILE = Join-Path $env:LOCALAPPDATA 'home'
    $env:TEMP = Split-Path $env:FACTORY_LOG -Parent; $env:TMP = $env:TEMP
    Start-Process $env:FACTORY_EXE -WorkingDirectory (Split-Path $env:FACTORY_EXE -Parent)
    Start-Sleep -Seconds 3
}

if (-not $ProcId) {
    $all = @(Get-Process -Name 'al-data-ai-usage' -ErrorAction SilentlyContinue | Where-Object { -not $env:FACTORY_EXE -or $_.Path -eq $env:FACTORY_EXE })
    if ($all.Count -ne 1) { Write-Result @{ ok = $false; error = "$($all.Count) widgets run, give -ProcId" } $false }
    $ProcId = $all[0].Id
}

function Get-Visible {
    @([FactoryWin]::Of($ProcId) | Where-Object { $_.Visible -and ($_.Box.Right - $_.Box.Left) -gt 1 -and ($_.Box.Bottom - $_.Box.Top) -gt 1 -and $_.Box.Left -gt -30000 })
}
# the widget itself carries the title; the menu, its flyouts, the tooltip and the toast do not
function Get-MenuRoot { Get-Visible | Where-Object { $_.Title -eq '' -and -not $_.NoActivate } | Select-Object -First 1 }

function Send-Tray([int]$down, [int]$up) {
    # NotifyIcon listens on a hidden window of its own for WM_USER + 1024, the mouse message in lParam
    foreach ($w in ([FactoryWin]::Of($ProcId) | Where-Object { $_.Class -like 'WindowsForms*' })) {
        foreach ($m in $down, $up) { [void][FactoryWin]::PostMessageW($w.Handle, 0x800, [IntPtr]::Zero, [IntPtr]$m) }
    }
}

# The menu opens at the cursor, maybe on another monitor: the picture covers the menu or the widget,
# never both, or it would take in whatever the owner has on the screen between them.
function Save-Shot([string]$file) {
    $v = @(Get-Visible)
    if (Get-MenuRoot) { $v = @($v | Where-Object { $_.Title -eq '' }) }
    if (-not $v.Count) { return $null }
    $m = 8
    $left = ($v | ForEach-Object { $_.Box.Left } | Measure-Object -Minimum).Minimum - $m
    $top = ($v | ForEach-Object { $_.Box.Top } | Measure-Object -Minimum).Minimum - $m
    $right = ($v | ForEach-Object { $_.Box.Right } | Measure-Object -Maximum).Maximum + $m
    $bottom = ($v | ForEach-Object { $_.Box.Bottom } | Measure-Object -Maximum).Maximum + $m
    $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($file)
    $bmp = New-Object Drawing.Bitmap ([int]($right - $left)), ([int]($bottom - $top))
    $g = [Drawing.Graphics]::FromImage($bmp)
    try {
        [FactoryWin]::Dpi()
        # only the windows themselves: what lies behind them is the owner's desktop
        $g.Clear([Drawing.Color]::Gray)
        foreach ($w in $v) {
            $size = New-Object Drawing.Size ($w.Box.Right - $w.Box.Left), ($w.Box.Bottom - $w.Box.Top)
            $g.CopyFromScreen($w.Box.Left, $w.Box.Top, [int]($w.Box.Left - $left), [int]($w.Box.Top - $top), $size)
        }
        $bmp.Save($path, [Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $g.Dispose(); $bmp.Dispose() }
    return $path
}

function ConvertTo-WindowList($list) {
    @($list | ForEach-Object { [ordered]@{ title = $_.Title; x = $_.Box.Left; y = $_.Box.Top; w = $_.Box.Right - $_.Box.Left; h = $_.Box.Bottom - $_.Box.Top; flyout = $_.NoActivate } })
}

switch ($Cmd) {
    { $_ -in 'windows', 'restart' } { $v = @(Get-Visible); Write-Result ([ordered]@{ ok = ($v.Count -gt 0); pid = $ProcId; windows = @(ConvertTo-WindowList $v) }) ($v.Count -gt 0) }

    'shot' {
        if (-not $Shot) { Write-Result @{ ok = $false; error = 'shot needs a file name' } $false }
        $p = Save-Shot $Shot
        Write-Result ([ordered]@{ ok = [bool]$p; file = $p; windows = @(ConvertTo-WindowList (Get-Visible)) }) ([bool]$p)
    }

    'hide' {
        Send-Tray 0x201 0x202
        Start-Sleep -Milliseconds 600
        Write-Result ([ordered]@{ ok = $true; windows = @(ConvertTo-WindowList (Get-Visible)) }) $true
    }

    'menu' {
        $codes = @{ Up = 0x26; Down = 0x28; Left = 0x25; Right = 0x27; Enter = 0x0D; Escape = 0x1B }
        # -File passes "Down,Right" as one string
        $list = @($Keys | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        foreach ($k in $list) { if (-not $codes.ContainsKey($k)) { Write-Result @{ ok = $false; error = "key ${k}: one of $($codes.Keys -join ', ')" } $false } }
        Send-Tray 0x204 0x205
        $root = $null
        for ($i = 0; $i -lt 20 -and -not $root; $i++) { Start-Sleep -Milliseconds 150; $root = Get-MenuRoot }
        if (-not $root) { Write-Result @{ ok = $false; error = 'the menu did not open' } $false }
        # one burst: the menu closes when it loses the foreground
        foreach ($k in $list) {
            [void][FactoryWin]::PostMessageW($root.Handle, 0x100, [IntPtr]$codes[$k], [IntPtr]1)
            [void][FactoryWin]::PostMessageW($root.Handle, 0x101, [IntPtr]$codes[$k], [IntPtr]1)
            Start-Sleep -Milliseconds 60
        }
        Start-Sleep -Milliseconds 350
        $file = if ($Shot) { Save-Shot $Shot } else { $null }
        $seen = @(ConvertTo-WindowList (Get-Visible))
        if (-not $KeepOpen) {
            # Escape closes one level at a time
            for ($i = 0; $i -lt 4 -and (Get-MenuRoot); $i++) { [void][FactoryWin]::PostMessageW($root.Handle, 0x100, [IntPtr]0x1B, [IntPtr]1); Start-Sleep -Milliseconds 150 }
        }
        Write-Result ([ordered]@{ ok = $true; file = $file; windows = $seen }) $true
    }
}
