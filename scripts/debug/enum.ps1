Add-Type -AssemblyName System.Windows.Forms
Add-Type @"
using System;using System.Collections.Generic;using System.Runtime.InteropServices;using System.Text;
public class WEnum{
 public delegate bool EnumProc(IntPtr h, IntPtr l);
 [DllImport("user32.dll")]public static extern bool EnumWindows(EnumProc cb, IntPtr l);
 [DllImport("user32.dll")]public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
 [DllImport("user32.dll")]public static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")]public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
 [DllImport("user32.dll")]public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
 public static List<string> All(){
   var res=new List<string>();
   EnumWindows(delegate(IntPtr h,IntPtr l){
     uint pid; GetWindowThreadProcessId(h,out pid);
     if(!IsWindowVisible(h)) return true;
     var t=new StringBuilder(256); GetWindowTextW(h,t,256);
     var c=new StringBuilder(256); GetClassNameW(h,c,256);
     res.Add(pid + "|" + c.ToString() + "|" + t.ToString());
     return true;}, IntPtr.Zero);
   return res; }
}
"@
$all = [WEnum]::All()
[Console]::OutputEncoding=[System.Text.Encoding]::UTF8
foreach($s in $all){ Write-Output $s }
Write-Output "---"
Get-Process CScanGUI -ErrorAction SilentlyContinue | ForEach-Object { Write-Output ("pid=" + $_.Id + " main=" + $_.MainWindowHandle) }