$ErrorActionPreference='Stop'
function Get-ArchiveHash([string]$path) {
 $stream=[IO.File]::OpenRead($path)
 $sha=[Security.Cryptography.SHA256]::Create()
 try { return ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-','') }
 finally { $sha.Dispose(); $stream.Dispose() }
}


Add-Type -AssemblyName System.IO.Compression.FileSystem
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
$root=(Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$dist=Join-Path $root 'dist'
$lib=Join-Path $dist 'mail-libs'
$cache=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'XayaLedger\mail-build-cache'
[IO.Directory]::CreateDirectory($lib)|Out-Null
[IO.Directory]::CreateDirectory($cache)|Out-Null
# Official NuGet immutable package versions, exact archive SHA-256, framework DLL.
$packages=@(
@('mailkit','5.2.0','03BBDD7320FBF4D61D2C9E66D410ADBB9485C33F9FE5AD32BA33F5ABE29530D8','lib/net48/MailKit.dll'),
@('mimekit.core','5.2.0','BB840F7489EF718D1D3194AAB3431E065E0592DA890FD1C9736B9C57064A250C','lib/net48/MimeKit.Core.dll'),
@('system.formats.asn1','10.0.0','2BD2B191AECE6D3172789241C8FB5E482CEA136E97D002A4940CCFC9C9834A3F','lib/net462/System.Formats.Asn1.dll'),
@('microsoft.bcl.asyncinterfaces','10.0.0','9463C891BFD03BE08936A5A35365377BBC24E48EB2CA47FBB5DB12E96D8EDF8D','lib/net462/Microsoft.Bcl.AsyncInterfaces.dll'),
@('system.threading.tasks.extensions','4.6.3','1ABC92C7517A021EAD7E79D0B7F3C70BE75BCE0FAC7CFE3B38E157D32245FF1A','lib/net462/System.Threading.Tasks.Extensions.dll'),
@('system.buffers','4.6.1','B00451E91D016FBEC091AD1E361F3A7015E1D91D4047F7E48A74455B2A673D79','lib/net462/System.Buffers.dll'),
@('system.memory','4.6.3','26078AEB758C9AE985E8BF851F973026061DA6A5EB4837204D0C2D2204C72955','lib/net462/System.Memory.dll'),
@('system.valuetuple','4.6.1','1DBF3B30F70D747411951103CC510A53C66AB4A376E9B8F20228A62669BA2D62','lib/net47/System.ValueTuple.dll'),
@('system.runtime.compilerservices.unsafe','6.1.2','5F6A7F53AF3465F92BEB6DA873EBE0E496206C313313B98BADEE4355A6B25937','lib/net462/System.Runtime.CompilerServices.Unsafe.dll'),
@('system.numerics.vectors','4.6.1','2BC500A86DCB02F2032D6D877F9E2D6E9E4A79080E57239B4198679D4031F2C7','lib/net462/System.Numerics.Vectors.dll')
)
$refs=@()
$redirects=@()
$utf=New-Object Text.UTF8Encoding($false)
foreach($p in $packages){
 $id,$v,$hash,$entry=$p
 $pkg=Join-Path $cache "$id.$v.nupkg"
 if(!(Test-Path -LiteralPath $pkg)){
  $staging=Join-Path $cache ("temporary-"+[Guid]::NewGuid().ToString('N'))
  try{
   Invoke-WebRequest -UseBasicParsing -Uri "https://api.nuget.org/v3-flatcontainer/$id/$v/$id.$v.nupkg" -OutFile $staging -TimeoutSec 60
   if((Get-ArchiveHash $staging) -ne $hash){throw "NuGet hash mismatch: $id $v"}
   [IO.File]::Move($staging,$pkg)
  }finally{if(Test-Path -LiteralPath $staging){Remove-Item -LiteralPath $staging -Force}}
 }
 if((Get-ArchiveHash $pkg) -ne $hash){throw "Cached NuGet hash mismatch: $id $v"}
 $zip=[IO.Compression.ZipFile]::OpenRead($pkg)
 try{
  $e=$zip.GetEntry($entry)
  if(!$e){throw "Missing locked DLL: $entry"}
  $dll=Join-Path $lib ([IO.Path]::GetFileName($entry))
  [IO.Compression.ZipFileExtensions]::ExtractToFile($e,$dll,$true)
  foreach($n in $zip.Entries|Where-Object {$_.FullName -match '^(LICENSE|NOTICE|THIRD-PARTY-NOTICES)(\.[A-Za-z0-9]+)?$'}){
   [IO.Compression.ZipFileExtensions]::ExtractToFile($n,(Join-Path $lib "$id-$($n.Name)"),$true)
  }
 }finally{$zip.Dispose()}
 $an=[Reflection.AssemblyName]::GetAssemblyName($dll)
 $token=([BitConverter]::ToString($an.GetPublicKeyToken())).Replace('-','').ToLowerInvariant()
 if($token){$redirects+="<dependentAssembly><assemblyIdentity name='$($an.Name)' publicKeyToken='$token' culture='neutral' /><bindingRedirect oldVersion='0.0.0.0-$($an.Version)' newVersion='$($an.Version)' /></dependentAssembly>"}
 if($id -ne 'system.valuetuple'){$refs+="/r:$dll"}
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.md') -Destination (Join-Path $lib 'THIRD-PARTY-NOTICES.md') -Force
$fr=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$exe=Join-Path $dist 'xledger-mail.exe'
$sources=@(Get-ChildItem -LiteralPath $PSScriptRoot -Filter *.cs -File | ForEach-Object FullName)
$sources+=(Join-Path $root 'output\common\OutputData.cs')
& (Join-Path $fr 'csc.exe') /nologo /target:exe /platform:x64 /optimize+ /nowarn:0649 "/out:$exe" "/r:$fr\System.Web.Extensions.dll" "/r:$fr\System.Security.dll" "/r:$fr\System.Xml.Linq.dll" @refs @sources
if($LASTEXITCODE -ne 0){throw 'Mail compilation failed'}
$config="<?xml version='1.0' encoding='utf-8'?><configuration><startup><supportedRuntime version='v4.0' sku='.NETFramework,Version=v4.8'/></startup><runtime><assemblyBinding xmlns='urn:schemas-microsoft-com:asm.v1'><probing privatePath='mail-libs'/>$($redirects -join '')</assemblyBinding></runtime></configuration>"
[IO.File]::WriteAllText($exe+'.config',$config,$utf)
Copy-Item -LiteralPath $exe -Destination (Join-Path $dist 'xledger-deliver-mail.exe') -Force
[IO.File]::WriteAllText((Join-Path $dist 'xledger-deliver-mail.exe.config'),$config,$utf)
Write-Output 'Built isolated mail entry points (xledger-mail and xledger-deliver-mail).'
$global:LASTEXITCODE=0
