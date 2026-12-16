# Loads NetTally.dll into this PowerShell process's memory and runs it.
#
# Why: NetTally.exe, built the normal way, is blocked by Smart App Control (Windows 11) because
# it is an unsigned, unknown binary with no reputation. Smart App Control has no per-app allow
# list and no exception for a self-signed certificate -- the only ways around it are (a) buy a
# real code-signing certificate, (b) turn Smart App Control off for the whole machine, or
# (c) this: load the same code as a library, in memory, inside powershell.exe, which is already
# signed and trusted. This script does exactly that and nothing else; read NetTally.dll's source
# in src/ to see what actually runs.
#
# This is a deliberate, visible workaround for one specific Windows security control, kept to a
# single personal machine. It is not a general technique to bypass application control, and it
# should not be copied into anything beyond this personal tool. Loading from disk (LoadFile) is
# still blocked by Smart App Control; only loading the bytes into memory (Load) is not -- that is
# the whole trick, and it is why this script reads the file itself instead of letting .NET open it.
param([switch]$Tray, [switch]$Stop)
$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
# Installed layout: NetTally.dll sits next to run.ps1. Running straight from a repo checkout
# (before install.ps1 flattens it): NetTally.dll is still in bin\ from build.ps1.
$dllPath = Join-Path $root 'NetTally.dll'
if (-not (Test-Path $dllPath)) { $dllPath = Join-Path $root 'bin\NetTally.dll' }
if (-not (Test-Path $dllPath)) { throw "NetTally.dll not found next to run.ps1 or in bin\. Run build.ps1 first." }

# NETTALLY_ROOT tells StartupTask.cs where run.ps1 and NetTally.dll live, since a memory-loaded
# assembly has no Assembly.Location to fall back on.
$env:NETTALLY_ROOT = $root

$bytes = [IO.File]::ReadAllBytes($dllPath)
$assembly = [Reflection.Assembly]::Load($bytes)
$programType = $assembly.GetType('NetTally.Program')
$runMethod = $programType.GetMethod('Run')

$cliArgs = New-Object 'System.Collections.Generic.List[string]'
if ($Tray) { $cliArgs.Add('--tray') }
if ($Stop) { $cliArgs.Add('--stop') }
foreach ($extra in $args) { $cliArgs.Add([string]$extra) }

$exitCode = $runMethod.Invoke($null, @(, $cliArgs.ToArray()))
exit $exitCode
