Option Explicit
Dim shell,fs,base,exe,code,data,ret
Set fs = CreateObject("Scripting.FileSystemObject")
Set shell = CreateObject("WScript.Shell")
base = fs.GetParentFolderName(WScript.ScriptFullName)
exe = fs.BuildPath(base,"Ledger.exe")
data = fs.BuildPath(base,"data")
If Not fs.FileExists(exe) Or Not fs.FileExists(fs.BuildPath(data,"ledger.sqlite")) Then WScript.Quit 2
shell.CurrentDirectory = base
code = shell.Run("""" & exe & """ sync --quiet",0,True)
On Error Resume Next
Set ret = fs.CreateTextFile(fs.BuildPath(data,"last-quiet-status.txt"),True)
ret.WriteLine Now & " exit=" & CStr(code)
ret.Close
On Error GoTo 0
WScript.Quit code
