Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type @"
using System;using System.Runtime.InteropServices;
public class W{
 [DllImport("user32.dll")]public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")]public static extern bool ShowWindow(IntPtr h,int c);
 [DllImport("user32.dll")]public static extern bool GetWindowRect(IntPtr h,out R r);
 [StructLayout(LayoutKind.Sequential)]public struct R{public int L,T,Rt,B;}
}
"@
$p=Get-Process CScanGUI -ErrorAction SilentlyContinue | Select-Object -First 1
if(-not $p){Write-Host "no process";exit}
[W]::ShowWindow($p.MainWindowHandle,9)|Out-Null   # SW_RESTORE
[W]::ShowWindow($p.MainWindowHandle,3)|Out-Null   # SW_MAXIMIZE
[W]::SetForegroundWindow($p.MainWindowHandle)|Out-Null
Start-Sleep -Milliseconds 1400
$r=New-Object W+R
[W]::GetWindowRect($p.MainWindowHandle,[ref]$r)|Out-Null
$w=$r.Rt-$r.L; $h=$r.B-$r.T
$bmp=New-Object System.Drawing.Bitmap($w,$h)
$g=[System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($r.L,$r.T,0,0,$bmp.Size)
$bmp.Save($args[0],[System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose();$bmp.Dispose()
Write-Host ("rect "+$r.L+","+$r.T+" "+$w+"x"+$h)
