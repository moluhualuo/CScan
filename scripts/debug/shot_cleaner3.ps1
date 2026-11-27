# shot_cleaner3.ps1 - capture the "一键清理" dialog without cleaning anything.
#   1. click 一键清理 on the main window
#   2. if the elevation prompt appears, answer 否 (stay non-elevated)
#   3. screenshot the resulting dialog
#   4. close it with WM_CLOSE; never touches 开始清理 / 全选 / 全不选
param(
    [Parameter(Mandatory=$true)][string]$Out,
    [string]$ProcName = 'CScanGUI_new'
)

Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public class D4 {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int t, bool repaint);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);

    [StructLayout(LayoutKind.Sequential)] public struct R { public int L, T, Rt, B; }

    public static string Text(IntPtr h) { var s = new StringBuilder(512); GetWindowTextW(h, s, 512); return s.ToString(); }
    public static string Cls(IntPtr h) { var s = new StringBuilder(256); GetClassNameW(h, s, 256); return s.ToString(); }

    public static List<IntPtr> VisibleTops(uint pidTarget) {
        var res = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr l) {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid == pidTarget && IsWindowVisible(h)) res.Add(h);
            return true;
        }, IntPtr.Zero);
        return res;
    }

    public static IntPtr VisibleTopByTitle(uint pidTarget, string part) {
        foreach (IntPtr h in VisibleTops(pidTarget))
            if (Text(h).Contains(part)) return h;
        return IntPtr.Zero;
    }

    public static bool ClickChildContaining(IntPtr root, string part) {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(root, delegate(IntPtr h, IntPtr l) {
            if (Text(h).Contains(part)) { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        if (found == IntPtr.Zero) return false;
        SendMessage(found, 0x00F5, IntPtr.Zero, IntPtr.Zero);   // BM_CLICK
        return true;
    }

    public static bool ChildCentre(IntPtr root, string text, out int cx, out int cy) {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(root, delegate(IntPtr h, IntPtr l) {
            if (Text(h) == text) { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        cx = 0; cy = 0;
        if (found == IntPtr.Zero) return false;
        R r; GetWindowRect(found, out r);
        cx = (r.L + r.Rt) / 2; cy = (r.T + r.B) / 2;
        return true;
    }

    public static void Click(int x, int y) {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(250);
        mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
        System.Threading.Thread.Sleep(80);
        mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
    }

    public static void CloseWindow(IntPtr h) { SendMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero); }
}
"@

function Save-Window([IntPtr]$h, [string]$path) {
    $r = New-Object D4+R
    [void][D4]::GetWindowRect($h, [ref]$r)
    $w = $r.Rt - $r.L; $ht = $r.B - $r.T
    if ($w -le 0 -or $ht -le 0) { Write-Host "BAD RECT ${w}x${ht}"; return $false }
    $bmp = New-Object System.Drawing.Bitmap($w, $ht)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size)
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Write-Host ("saved {0}  {1}x{2}" -f $path, $w, $ht)
    return $true
}

function Show-Windows([string]$tag) {
    Write-Host "--- visible windows ($tag) ---"
    foreach ($h in [D4]::VisibleTops($pid32)) {
        $t = [D4]::Text($h)
        if ($t.Length -gt 0) { Write-Host ("  [{0}] '{1}'" -f [D4]::Cls($h), $t) }
    }
}

$proc = Get-Process $ProcName -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $proc) { Write-Host "PROCESS GONE"; exit 1 }
$pid32 = [uint32]$proc.Id

$main = [D4]::VisibleTopByTitle($pid32, 'C 盘空间扫描工具')
if ($main -eq [IntPtr]::Zero) { Write-Host "NO MAIN WINDOW"; exit 1 }

[void][D4]::BringWindowToTop($main)
[void][D4]::SetForegroundWindow($main)
Start-Sleep -Milliseconds 800

# step 1: click 一键清理
$cx = 0; $cy = 0
if (-not [D4]::ChildCentre($main, '一键清理', [ref]$cx, [ref]$cy)) { Write-Host "button not found"; exit 2 }
Write-Host ("step1: clicking 一键清理 at {0},{1}" -f $cx, $cy)
[D4]::Click($cx, $cy)
Start-Sleep -Seconds 3
Show-Windows "after clicking 一键清理"

# step 2: answer the elevation prompt with 否
$prompt = [D4]::VisibleTopByTitle($pid32, '需要管理员权限')
if ($prompt -ne [IntPtr]::Zero) {
    Write-Host "step2: elevation prompt -> clicking 否 (stay non-elevated)"
    if (-not [D4]::ClickChildContaining($prompt, '否')) { Write-Host "否 not found"; exit 3 }
    Start-Sleep -Seconds 3
} else {
    Write-Host "step2: no elevation prompt"
}
Show-Windows "after answering prompt"

# step 3: screenshot the cleaner dialog
$dlg = [D4]::VisibleTopByTitle($pid32, '一键清理')
if ($dlg -eq [IntPtr]::Zero) { Write-Host "cleaner dialog not open"; exit 4 }
[void][D4]::MoveWindow($dlg, 60, 60, 780, 600, $true)
[void][D4]::BringWindowToTop($dlg)
[void][D4]::SetForegroundWindow($dlg)
Start-Sleep -Milliseconds 1200
[void](Save-Window $dlg $Out)

# step 4: close it untouched
[D4]::CloseWindow($dlg)
Start-Sleep -Milliseconds 1000
Write-Host ("step4: dialog closed = " + ([D4]::VisibleTopByTitle($pid32, '一键清理') -eq [IntPtr]::Zero))
