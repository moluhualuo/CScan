@echo off
setlocal
chcp 65001 >nul
pushd "%~dp0.."
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist build mkdir build
set "OUTPUT=build\CScanGUI_v3.exe"
if not "%~1"=="" set "OUTPUT=%~1"
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  /out:"%OUTPUT%" src\CScanUI.cs src\DiskUsageScanner.cs src\TreemapControl.cs src\RecycleBinAction.cs src\MemoryScanner.cs
set BUILD_EXIT=%ERRORLEVEL%
popd
echo EXIT=%BUILD_EXIT%
exit /b %BUILD_EXIT%
