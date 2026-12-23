@echo off
cd /d "%~dp0"
set "FR=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist dist mkdir dist
"%FR%\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /out:dist\xledger.exe /r:"%FR%\System.Web.Extensions.dll" core\Ledger.cs core\NativeSqlite.cs protocol\CaptureContract.cs
if errorlevel 1 exit /b %errorlevel%
"%FR%\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /out:dist\xledger-wechat.exe /r:"%FR%\WPF\UIAutomationClient.dll" /r:"%FR%\WPF\UIAutomationTypes.dll" /r:"%FR%\WPF\WindowsBase.dll" /r:"%FR%\System.Web.Extensions.dll" providers\wechat\Collector.cs providers\wechat\Program.cs
exit /b %errorlevel%
