# Stops NetTally, removes the startup task and the program. Usage data is kept unless you pass -RemoveData.
param([switch]$RemoveData)
$ErrorActionPreference = 'Stop'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    if ($RemoveData) { $argList += '-RemoveData' }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $argList
    exit
}

try {
    # NetTally runs loaded inside powershell.exe (see run.ps1), so there is no NetTally.exe
    # process to stop by name. Ask it to shut down through its own stop signal first --
    # this is the reliable path; schtasks /End does not always reach it (conhost.exe
    # --headless can detach the real process from Task Scheduler's job tracking).
    $installedRunScript = Join-Path (Join-Path $env:ProgramFiles 'NetTally') 'run.ps1'
    if (Test-Path $installedRunScript) {
        # The script path contains a space ("Program Files"). Windows PowerShell 5.1's
        # Start-Process joins -ArgumentList items with spaces WITHOUT quoting them, so the
        # path must carry its own quotes. Unquoted, -File gets only "C:\Program" and fails.
        $p = Start-Process powershell.exe -ArgumentList @(
            '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', "`"$installedRunScript`"", '-Stop'
        ) -PassThru -WindowStyle Hidden
        $p.WaitForExit(5000) | Out-Null
        Start-Sleep -Seconds 2
    }
    # Best-effort backstop: match by command line. This can fail to find the process on a
    # machine where Group Policy hides process command lines from WMI -- if NetTally is still
    # running afterwards, end it by hand in Task Manager's Details tab.
    Get-CimInstance Win32_Process -Filter "Name = 'powershell.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -like '*NetTally\run.ps1*' } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    schtasks.exe /Delete /TN NetTally /F 2>$null | Out-Null
    Start-Sleep -Milliseconds 500
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue (Join-Path $env:ProgramFiles 'NetTally')

    $data = Join-Path $env:LOCALAPPDATA 'NetTally'
    if ($RemoveData) {
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $data
        Write-Host 'NetTally and its usage data were removed.'
    } else {
        Write-Host "NetTally was removed. Usage data kept in $data"
    }
}
catch {
    Write-Host "Uninstall failed: $_" -ForegroundColor Red
}
Read-Host 'Press Enter to close'
