Add-Type -AssemblyName System.Drawing,System.Windows.Forms
Add-Type @"
using System;using System.Collections.Generic;using System.Runtime.InteropServices;using System.Text;
public class WW{
 public delegate bool EnumProc(IntPtr h, IntPtr l);
 [DllImport("user32.dll")]public static extern bool EnumWindows(EnumProc cb, IntPtr l);
 [DllImport("user32.dll")]public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
 [DllImport("user32.dll")]public static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")]public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
 [DllImport("user32.dll")]public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")]public static extern bool GetWindowRect(IntPtr h,out R r);
 [DllImport("user32.dll")]public static extern bool MoveWindow(IntPtr h,int x,int y,int w,int t,bool repaint);
 [StructLayout(LayoutKind.Sequential)]public struct R{public int L,T,Rt,B;}
 public static List<IntPtr> ForPid(uint target){
   var res=new List<IntPtr>();
   EnumWindows(delegate(IntPtr h,IntPtr l){
     uint pid; GetWindowThreadProcessId(h,out pid);
     if(pid==target && IsWindowVisible(h)) res.Add(h);
     return true;}, IntPtr.Zero);
   return res; }
 public static string Title(IntPtr h){ var sb=new StringBuilder(256); GetWindowTextW(h,sb,256); return sb.ToString(); }
}
"@
$p = Get-Process CScanGUI -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $p) { Write-Host "no proc"; exit 1 }
$dlg = $null
foreach ($wh in [WW]::ForPid([uint32]$p.Id)) {
  $t = [WW]::Title($wh)
  Write-Host ("win: '" + $t + "'")
  if ($t -like "*一键清理*") { $dlg = $wh }
}
if ($dlg -eq $null) { Write-Host "cleaning dialog not open"; exit 2 }
[WW]::MoveWindow($dlg, 20, 20, 900, 620, $true) | Out-Null
[WW]::SetForegroundWindow($dlg) | Out-Null
Start-Sleep -Milliseconds 700
$r = New-Object WW+R
[WW]::GetWindowRect($dlg,[ref]$r)|Out-Null
$w=$r.Rt-$r.L; $h=$r.B-$r.T
$bmp = New-Object System.Drawing.Bitmap($w,$h)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($r.L,$r.T,0,0,$bmp.Size)
$bmp.Save($args[0],[System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose();$bmp.Dispose()
Write-Host ("saved " + $args[0] + " " + $w + "x" + $h)