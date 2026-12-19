Option Explicit

' T605 Studio launcher.
' Starts the app through the Microsoft-signed dotnet.exe host, so SmartScreen
' does not block an unsigned application executable when the user double-clicks.
Dim fso, shell, baseDir, dllPath, dotnetPath, cmd, i, args
Set fso = CreateObject("Scripting.FileSystemObject")
Set shell = CreateObject("WScript.Shell")

baseDir = fso.GetParentFolderName(WScript.ScriptFullName)
dllPath = fso.BuildPath(fso.BuildPath(baseDir, "app-v3"), "T605Driver.dll")
If Not fso.FileExists(dllPath) Then
    MsgBox "app-v3\T605Driver.dll was not found. Extract the whole T605-Driver folder and try again.", vbCritical, "T605 Studio"
    WScript.Quit 1
End If

dotnetPath = shell.ExpandEnvironmentStrings("%ProgramFiles%") & "\dotnet\dotnet.exe"
If Not fso.FileExists(dotnetPath) Then
    MsgBox "Microsoft .NET 8 Desktop Runtime is required. Install it from https://dotnet.microsoft.com/download/dotnet/8.0", vbCritical, "T605 Studio"
    WScript.Quit 1
End If

cmd = """" & dotnetPath & """ """ & dllPath & """"
Set args = WScript.Arguments
For i = 0 To args.Count - 1
    cmd = cmd & " """ & Replace(args(i), """", """""") & """"
Next

shell.CurrentDirectory = baseDir
shell.Run cmd, 0, False
