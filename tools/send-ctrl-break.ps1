param([int]$TargetPid)
Add-Type -Name K32 -Namespace Native -MemberDefinition '
[DllImport("kernel32.dll", SetLastError=true)] public static extern bool FreeConsole();
[DllImport("kernel32.dll", SetLastError=true)] public static extern bool AttachConsole(uint pid);
[DllImport("kernel32.dll", SetLastError=true)] public static extern bool GenerateConsoleCtrlEvent(uint evt, uint pgid);
[DllImport("kernel32.dll", SetLastError=true)] public static extern bool SetConsoleCtrlHandler(IntPtr h, bool add);
'
[Native.K32]::FreeConsole() | Out-Null
if (-not [Native.K32]::AttachConsole([uint32]$TargetPid)) { throw "AttachConsole($TargetPid) failed: $([Runtime.InteropServices.Marshal]::GetLastWin32Error())" }
[Native.K32]::SetConsoleCtrlHandler([IntPtr]::Zero, $true) | Out-Null
if (-not [Native.K32]::GenerateConsoleCtrlEvent(1, 0)) { throw "GenerateConsoleCtrlEvent failed: $([Runtime.InteropServices.Marshal]::GetLastWin32Error())" }
Start-Sleep -Milliseconds 500
"CTRL_BREAK sent to console of pid $TargetPid"
