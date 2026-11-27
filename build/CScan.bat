@echo off
chcp 65001 >nul
"%~dp0CScan.exe" %*
if exist "%~dp0cscan_report.html" start "" "%~dp0cscan_report.html"
echo.
pause