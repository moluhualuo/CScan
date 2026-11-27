Add-Type -AssemblyName System.Drawing,System.Windows.Forms
Add-Type @"
using System;using System.Runtime.InteropServices;
public class Clk{
 [DllImport("user32.dll")]public static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")]public static extern void mouse_event(uint f,uint dx,uint dy,uint d,IntPtr e);
 public static void Go(int x,int y){
   SetCursorPos(x,y); System.Threading.Thread.Sleep(250);
   mouse_event(0x0002,0,0,0,IntPtr.Zero); System.Threading.Thread.Sleep(70);
   mouse_event(0x0004,0,0,0,IntPtr.Zero);
 }
}
"@
# 一键清理 button centre: x=708+54=762, y=138+15=153
[Clk]::Go(762,153)
Start-Sleep -Milliseconds 3000
$vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
$bmp = New-Object System.Drawing.Bitmap($vs.Width,$vs.Height)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($vs.Left,$vs.Top,0,0,$bmp.Size)
$bmp.Save($args[0],[System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose();$bmp.Dispose()
Write-Output ("saved " + $args[0])