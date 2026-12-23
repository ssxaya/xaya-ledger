$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$OutputEncoding=[Text.Encoding]::UTF8
$root=(Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$dist=Join-Path $root 'dist'
$lib=Join-Path $dist 'mail-libs'
if(!(Test-Path -LiteralPath (Join-Path $dist 'xledger-mail.exe'))){& (Join-Path $PSScriptRoot 'build.ps1')}
$fr=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$exe=Join-Path $dist 'mail-local-selftest.exe'
$refs=@(Get-ChildItem -LiteralPath $lib -Filter *.dll -File | Where-Object Name -ne 'System.ValueTuple.dll' | ForEach-Object {"/r:$($_.FullName)"})
$sources=@(Get-ChildItem -LiteralPath $PSScriptRoot -Filter *.cs -File | ForEach-Object FullName)
$sources+=Join-Path $root 'output\common\OutputData.cs'
$sources+=Join-Path $PSScriptRoot 'tests\SelfTest.cs'
$base=[IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$tmp=Join-Path $base ('xledger-mail-local-smtp-'+[guid]::NewGuid().ToString('N'))
$old=$env:XLEDGER_MAIL_HOME
$env:XLEDGER_MAIL_HOME=$tmp
try{
 & (Join-Path $fr 'csc.exe') /nologo /target:exe /platform:x64 /optimize+ /nowarn:0649 /define:MAIL_TEST /main:XLedger.Mail.MailSelfTest "/out:$exe" "/r:$fr\System.Web.Extensions.dll" "/r:$fr\System.Security.dll" "/r:$fr\System.Xml.Linq.dll" @refs @sources
 if($LASTEXITCODE -ne 0){throw 'SMTP fixture compilation failed'}
 Copy-Item -LiteralPath (Join-Path $dist 'xledger-mail.exe.config') -Destination ($exe+'.config') -Force
 & $exe
 if($LASTEXITCODE -ne 0){throw 'SMTP fixture test failed'}
}finally{
 $env:XLEDGER_MAIL_HOME=$old
 $target=[IO.Path]::GetFullPath($tmp)
 if((Test-Path -LiteralPath $target) -and $target.StartsWith($base,[StringComparison]::OrdinalIgnoreCase) -and ([IO.Path]::GetFileName($target) -match '^xledger-mail-local-smtp-[0-9a-f]{32}$')){Remove-Item -LiteralPath $target -Recurse -Force}
 foreach($p in @($exe,($exe+'.config'))){if(Test-Path -LiteralPath $p){Remove-Item -LiteralPath $p -Force}}
}
$global:LASTEXITCODE=0
