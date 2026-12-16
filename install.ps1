# Builds NetTally, copies it to Program Files, registers it to start at logon, and starts it.
# Run install.cmd (or this script); it asks for administrator rights once.
#
# NetTally runs as a DLL loaded into memory by run.ps1, not as its own .exe -- see run.ps1 and
# README "How it runs" for why.
$ErrorActionPreference = 'Stop'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Start-Process powershell.exe -Verb RunAs -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    exit
}

try {
    & (Join-Path $PSScriptRoot 'build.ps1')

    # Program Files is writable only by administrators. The app runs elevated at every logon,
    # so it must not run from a folder a normal process could change.
    $target = Join-Path $env:ProgramFiles 'NetTally'
    $existingRunScript = Join-Path $target 'run.ps1'
    if (Test-Path $existingRunScript) {
        # Ask any already-running copy to shut down (works regardless of how it was started;
        # see TrayApp.SignalStop and run.ps1's header comment for why this exists).
        # The script path contains a space ("Program Files"). Windows PowerShell 5.1's
        # Start-Process joins -ArgumentList items with spaces WITHOUT quoting them, so the
        # path must carry its own quotes. Unquoted, -File gets only "C:\Program" and fails.
        $p = Start-Process powershell.exe -ArgumentList @(
            '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', "`"$existingRunScript`"", '-Stop'
        ) -PassThru -WindowStyle Hidden
        $p.WaitForExit(5000) | Out-Null
        Start-Sleep -Seconds 2
    }
    # Best-effort backstop in case nothing answered the stop signal (e.g. a first-ever install).
    Get-CimInstance Win32_Process -Filter "Name = 'powershell.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -like '*NetTally\run.ps1*' } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 500

    New-Item -ItemType Directory -Force -Path $target | Out-Null
    Copy-Item -Path (Join-Path $PSScriptRoot 'bin\NetTally.dll') -Destination $target -Force
    Copy-Item -Path (Join-Path $PSScriptRoot 'run.ps1') -Destination $target -Force

    $runScript = Join-Path $target 'run.ps1'
    $errLog = Join-Path $env:TEMP ('NetTally-register-' + [Guid]::NewGuid().ToString('N') + '.log')
    try {
        $p = Start-Process powershell.exe -ArgumentList @(
            '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', "`"$runScript`"", '--register-startup'
        ) -Wait -PassThru -WindowStyle Hidden -RedirectStandardError $errLog
        if ($p.ExitCode -ne 0) {
            $detail = if (Test-Path $errLog) { (Get-Content $errLog -Raw).Trim() } else { '' }
            $message = 'Could not register the startup task.'
            if ($detail) { $message = $message + ' ' + $detail }
            throw $message
        }
    } finally {
        Remove-Item $errLog -ErrorAction SilentlyContinue
    }

    schtasks.exe /Run /TN NetTally | Out-Null
    Write-Host ''
    Write-Host "NetTally is installed in $target and starts at every logon."
    Write-Host 'Look for its icon in the system tray (you may need to open the ^ overflow).'
    Write-Host ''
    Write-Host 'Note: NetTally runs loaded inside a PowerShell process (see README) because' -ForegroundColor Yellow
    Write-Host 'Smart App Control on this PC blocks unsigned .exe files. In Task Manager it' -ForegroundColor Yellow
    Write-Host 'appears as "Windows PowerShell", not "NetTally".' -ForegroundColor Yellow
}
catch {
    Write-Host "Install failed: $_" -ForegroundColor Red
}
Read-Host 'Press Enter to close'
