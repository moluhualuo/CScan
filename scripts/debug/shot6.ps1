$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing,System.Windows.Forms
Add-Type @"
using System;using System.Collections.Generic;using System.Runtime.InteropServices;using System.Text;
public class WU{
 public delegate bool EnumProc(IntPtr h, IntPtr l);
 [DllImport("user32.dll")]public static extern bool EnumWindows(EnumProc cb, IntPtr l);
 [DllImport("user32.dll")]public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
 [DllImport("user32.dll")]public static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32.dll")]public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
 [DllImport("user32.dll")]public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")]public static extern bool ShowWindow(IntPtr h,int c);
 [DllImport("user32.dll")]public static extern bool GetWindowRect(IntPtr h,out R r);
 [StructLayout(LayoutKind.Sequential)]public struct R{public int L,T,Rt,B;}
 [DllImport("user32.dll")]public static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")]public static extern void mouse_event(uint f,uint dx,uint dy,uint d,IntPtr e);
 public static void ClickAt(int x,int y){
   SetCursorPos(x,y);
   System.Threading.Thread.Sleep(150);
   mouse_event(0x0002,0,0,0,IntPtr.Zero);
   System.Threading.Thread.Sleep(60);
   mouse_event(0x0004,0,0,0,IntPtr.Zero);
 }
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
$log = New-Object System.Collections.Generic.List[string]
$p = Get-Process CScanGUI -ErrorAction SilentlyContinue | Select-Object -First 1
$log.Add("pid=" + $p.Id + " main=" + $p.MainWindowHandle)
$main = $p.MainWindowHandle
[WU]::ShowWindow($main,3)|Out-Null
[WU]::SetForegroundWindow($main)|Out-Null
Start-Sleep -Milliseconds 1000

$root = [System.Windows.Automation.AutomationElement]::FromHandle($main)
$log.Add("root=" + $root.Current.Name + " type=" + $root.Current.ControlType.ProgrammaticName)
$c = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
$btns = $root.FindAll([System.Windows.Automation.TreeScope]::Subtree, $c)
$log.Add("buttons(subtree)=" + $btns.Count)
$btns2 = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $c)
$log.Add("root-buttons=" + $btns2.Count)
# enumerate via desktop root, match by process id
$pc = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, [int]$p.Id)
$mine = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $pc)
$log.Add("desktop-children-of-pid=" + $mine.Count)
foreach ($w in $mine) {
  $log.Add("  win name='" + $w.Current.Name + "' class=" + $w.Current.ClassName)
  $bb = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)
  $log.Add("    buttons=" + $bb.Count)
  foreach ($b in $bb) {
    $r = $b.Current.BoundingRectangle
    $log.Add("      btn name='" + $b.Current.Name + "' en=" + $b.Current.IsEnabled + " x=" + [int]$r.X + " y=" + [int]$r.Y + " w=" + [int]$r.Width)
  }
}
$all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
$log.Add("descendants=" + $all.Count)
$target = $null
foreach ($e in $all) {
  try {
    if ($e.Current.Name -match "一键清理") { $target = $e; $log.Add("FOUND clean element") }
  } catch { }
}
$target2 = $null
if ($mine.Count -gt 0) {
  $bb = $mine[0].FindAll([System.Windows.Automation.TreeScope]::Descendants, $c)
  $bestX = -1
  foreach ($b in $bb) {
    $r = $b.Current.BoundingRectangle
    if ($b.Current.IsEnabled -and $r.Y -lt 200 -and [int]$r.X -gt $bestX) { $bestX = [int]$r.X; $target2 = $b }
  }
}
if ($target -ne $null) {
  $r = $target.Current.BoundingRectangle
  $cx=[int]($r.X+$r.Width/2); $cy=[int]($r.Y+$r.Height/2)
  $log.Add("click at " + $cx + "," + $cy)
  [WU]::ClickAt($cx,$cy)
  Start-Sleep -Milliseconds 2500
  $wins2 = [WU]::ForPid([uint32]$p.Id)
  $log.Add("windows after=" + $wins2.Count)
  foreach ($wh in $wins2) {
    $rr = New-Object WU+R
    [WU]::GetWindowRect($wh,[ref]$rr)|Out-Null
    $log.Add("  win " + ($rr.Rt-$rr.L) + "x" + ($rr.B-$rr.T))
  }
} else { $log.Add("no target button") }

$vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
$bmp = New-Object System.Drawing.Bitmap($vs.Width,$vs.Height)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($vs.Left,$vs.Top,0,0,$bmp.Size)
$bmp.Save($args[0],[System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose();$bmp.Dispose()
$log.Add("saved " + $args[0])
[System.IO.File]::WriteAllLines($args[1], $log, (New-Object System.Text.UTF8Encoding($false)))