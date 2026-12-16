# Builds bin\NetTally.dll with the C# compiler that ships with Windows (.NET Framework 4.x).
# No SDK, NuGet or internet access needed.
#
# This is a library, not an .exe: run.ps1 loads it into PowerShell's memory with
# [Reflection.Assembly]::Load(bytes) and calls NetTally.Program.Run(args) directly.
# See README "How it runs" for why.
$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    throw "C# compiler not found at $csc. NetTally needs 64-bit Windows with .NET Framework 4.x (built into Windows 10 and 11)."
}

$out = Join-Path $root 'bin'
New-Item -ItemType Directory -Force -Path $out | Out-Null

$sources = Get-ChildItem -Path (Join-Path $root 'src') -Filter '*.cs' | ForEach-Object { $_.FullName }

& $csc /nologo /target:library /platform:x64 /optimize+ /codepage:65001 `
    "/out:$out\NetTally.dll" `
    /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    $sources

if ($LASTEXITCODE -ne 0) { throw "Build failed (csc exit code $LASTEXITCODE)." }
Write-Host "Built $out\NetTally.dll"
