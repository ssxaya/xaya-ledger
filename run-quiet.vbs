Option Explicit
' Hidden launcher for explicitly configured xledger jobs. Job executor owns run logs.
Dim fso, shell, args, job, db, exe, cmd, code, scheduled, logdir, log, stamp, i, re
Set fso = CreateObject("Scripting.FileSystemObject")
Set shell = CreateObject("WScript.Shell")
Set args = WScript.Arguments
If args.Count < 2 Or args.Count > 3 Then WScript.Quit 2
job = args(0)
Set re = New RegExp
re.Pattern = "^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$"
If Not re.Test(job) Then WScript.Quit 2
db = fso.GetAbsolutePathName(args(1))
If InStr(db, Chr(34)) > 0 Then WScript.Quit 2
scheduled = ""
If args.Count = 3 Then
  If args(2) <> "--scheduled" Then WScript.Quit 2
  scheduled = " --scheduled"
End If
exe = fso.BuildPath(fso.GetParentFolderName(WScript.ScriptFullName), "xledger.exe")
cmd = Chr(34) & exe & Chr(34) & " job run " & job & " --db " & Chr(34) & db & Chr(34) & scheduled
code = 2
On Error Resume Next
If fso.FileExists(exe) Then
  code = shell.Run(cmd, 0, True)
  If Err.Number <> 0 Then code = 2
End If
If code <> 0 Then
  Err.Clear
  logdir = fso.BuildPath(fso.GetParentFolderName(db), "jobs")
  If Not fso.FolderExists(logdir) Then fso.CreateFolder logdir
  logdir = fso.BuildPath(logdir, "launcher")
  If Not fso.FolderExists(logdir) Then fso.CreateFolder logdir
  stamp = Year(Now) & Right("0" & Month(Now), 2) & Right("0" & Day(Now), 2) & "-" & Right("0" & Hour(Now), 2) & Right("0" & Minute(Now), 2) & Right("0" & Second(Now), 2)
  i = 0
  Do
    log = fso.BuildPath(logdir, job & "-" & stamp & "-" & i & ".log")
    i = i + 1
  Loop While fso.FileExists(log)
  Dim stream
  Set stream = fso.CreateTextFile(log, False)
  If Err.Number = 0 Then
    stream.WriteLine "job=" & job & " launcher_exit=" & code & " checked_at=" & Now
    stream.Close
  End If
End If
On Error GoTo 0
WScript.Quit code
