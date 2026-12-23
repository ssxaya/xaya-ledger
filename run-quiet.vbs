Option Explicit
Dim shell,fs,base,exe,code,data,ret,provider,source,re
If WScript.Arguments.Count <> 2 Then WScript.Quit 2
provider=WScript.Arguments(0)
source=WScript.Arguments(1)
Set re=New RegExp
re.Pattern="^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$"
If Not re.Test(provider) Or Not re.Test(source) Then WScript.Quit 2
Set fs=CreateObject("Scripting.FileSystemObject")
Set shell=CreateObject("WScript.Shell")
base=fs.BuildPath(fs.GetParentFolderName(WScript.ScriptFullName),"dist")
exe=fs.BuildPath(base,"xledger.exe")
data=fs.BuildPath(base,"data")
If Not fs.FileExists(exe) Or Not fs.FileExists(fs.BuildPath(data,"ledger.sqlite")) Then WScript.Quit 2
shell.CurrentDirectory=base
code=shell.Run("""" & exe & """ sync --provider " & provider & " --source " & source & " --quiet",0,True)
On Error Resume Next
Set ret=fs.CreateTextFile(fs.BuildPath(data,"last-quiet-status.txt"),True)
ret.WriteLine Now & " exit=" & CStr(code)
ret.Close
On Error GoTo 0
WScript.Quit code
