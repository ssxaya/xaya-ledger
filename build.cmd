@echo off
cd /d "%~dp0"
set "FR=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
"%FR%\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /out:Ledger.exe /r:"%FR%\WPF\UIAutomationClient.dll" /r:"%FR%\WPF\UIAutomationTypes.dll" /r:"%FR%\WPF\WindowsBase.dll" /r:"%FR%\System.Web.Extensions.dll" Collector.cs NativeSqlite.cs Ledger.cs
exit /b %errorlevel%
