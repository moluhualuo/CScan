# grab.ps1 - restore the CScan GUI window, optionally select a tab, then screenshot it.
# usage: pwsh -File grab.ps1 <out.png> [tabIndex]
param(
    [Parameter(Mandatory=$true)][string]$Out,
    [int]$TabIndex = -1,
    [string]$ProcName = 'CScanGUI_new'
)

Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public class Grab {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int t, bool repaint);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);

    [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }

    public static IntPtr MainWindow(uint target) {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr l) {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid != target) return true;
            var c = new StringBuilder(128); GetClassNameW(h, c, 128);
            if (c.ToString().StartsWith("WindowsForms10.Window")) {
                var t = new StringBuilder(256); GetWindowTextW(h, t, 256);
                if (t.Length > 0) { found = h; return false; }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static IntPtr Tab(IntPtr root) {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(root, delegate(IntPtr h, IntPtr l) {
            var c = new StringBuilder(128); GetClassNameW(h, c, 128);
            if (c.ToString().Contains("SysTabControl32")) { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    // TCM_SETCURSEL = 0x130C, TCM_SETCURFOCUS = 0x1300
    public static void SelectTab(IntPtr tab, int index) {
        SendMessage(tab, 0x130C, (IntPtr)index, IntPtr.Zero);
        SendMessage(tab, 0x1300, (IntPtr)index, IntPtr.Zero);
    }

    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);
    public static void Click(int x, int y) {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(220);
        mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
        System.Threading.Thread.Sleep(80);
        mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
    }

    // WinForms TabControl ignores TCM_SETCURSEL, so click the tab header instead.
    // Header x offsets measured from the tab control's left edge; y sits just below its top.
    public static void ClickTabHeader(IntPtr tab, int index) {
        R tr; GetWindowRect(tab, out tr);
        int[] xs = { 46, 134, 204 };   // 扫描结果 / 深度扫描 / 清理计划
        if (index < 0 || index >= xs.Length) return;
        Click(tr.L + xs[index], tr.T + 20);
    }
}
"@

$proc = Get-Process $ProcName -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $proc) { Write-Host "PROCESS GONE"; exit 1 }

$h = [Grab]::MainWindow([uint32]$proc.Id)
if ($h -eq [IntPtr]::Zero) { Write-Host "NO MAIN WINDOW"; exit 1 }

# restore from minimized, then place at a known on-screen spot
[void][Grab]::ShowWindow($h, 9)   # SW_RESTORE
[void][Grab]::MoveWindow($h, 40, 40, 1400, 900, $true)
[void][Grab]::BringWindowToTop($h)
[void][Grab]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 900

if ($TabIndex -ge 0) {
    $tab = [Grab]::Tab($h)
    if ($tab -ne [IntPtr]::Zero) {
        [Grab]::ClickTabHeader($tab, $TabIndex)
        Start-Sleep -Milliseconds 1200
    } else {
        Write-Host "no tab control found"
    }
}

$r = New-Object Grab+R
[void][Grab]::GetWindowRect($h, [ref]$r)
$w = $r.Rt - $r.L; $ht = $r.B - $r.T
if ($w -le 0 -or $ht -le 0) { Write-Host "BAD RECT $w x $ht"; exit 1 }

$bmp = New-Object System.Drawing.Bitmap($w, $ht)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size)
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
Write-Host ("saved {0}  rect {1},{2} {3}x{4}" -f $Out, $r.L, $r.T, $w, $ht)
