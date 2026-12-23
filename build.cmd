@echo off
cd /d "%~dp0"
set "FR=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist dist mkdir dist
copy /Y run-quiet.vbs dist\run-quiet.vbs >nul
if errorlevel 1 exit /b %errorlevel%
"%FR%\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /out:dist\xledger.exe /r:"%FR%\System.Web.Extensions.dll" core\Ledger.cs core\Matching.cs core\CliV2.cs core\Facade.cs core\Jobs.cs core\NativeSqlite.cs protocol\CaptureContract.cs protocol\CaptureV2.cs core\Dataset.cs output\common\OutputData.cs
if errorlevel 1 exit /b %errorlevel%
"%FR%\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /out:dist\xledger-wechat.exe /r:"%FR%\WPF\UIAutomationClient.dll" /r:"%FR%\WPF\UIAutomationTypes.dll" /r:"%FR%\WPF\WindowsBase.dll" /r:"%FR%\System.Web.Extensions.dll" providers\wechat\Collector.cs providers\wechat\Program.cs
if errorlevel 1 exit /b %errorlevel%
"%FR%\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /out:dist\xledger-gen-basic.exe /r:"%FR%\System.Web.Extensions.dll" generators\basic\Program.cs output\common\OutputData.cs
if errorlevel 1 exit /b %errorlevel%
powershell.exe -NoProfile -ExecutionPolicy Bypass -File delivery\email\build.ps1
if errorlevel 1 exit /b %errorlevel%
"%FR%\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /out:dist\xledger-gen-document.exe /r:"%FR%\System.Web.Extensions.dll" /r:"%FR%\System.IO.Compression.dll" /r:"%FR%\System.IO.Compression.FileSystem.dll" generators\document\Program.cs output\common\OutputData.cs
if errorlevel 1 exit /b %errorlevel%
"%FR%\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /out:dist\xledger-gen-report.exe /r:"%FR%\System.Web.Extensions.dll" generators\report\Program.cs generators\report\ReportLocale.cs output\common\OutputData.cs
if errorlevel 1 exit /b %errorlevel%
"%FR%\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /out:dist\xledger-output.exe /r:"%FR%\System.Web.Extensions.dll" output\orchestrator\Program.cs output\common\OutputData.cs
exit /b %errorlevel%
