<#
.SYNOPSIS
Runs the Core unit checks (JSON, numbers, query strings, the ordered queue, the guard,
the HTTP pipeline against a loopback test server).

.DESCRIPTION
Compiles tests/unit with the Core (tools/compile.ps1 -Target unit), writes CPython
float data with tests/unit/gen_floats.py (repr() and float() of 200000 values) and
runs the checks. Output goes to tests/out/<RunName>/ (default unit). Exits 0 only
when every check passes.

.EXAMPLE
powershell -File tools/unit.ps1
#>
param(
	[string]$RunName = "unit",
	[int]$Floats = 200000,
	[string]$Python = "python"
)

$ErrorActionPreference = "Continue"
$repo = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $repo ("tests\out\" + $RunName)
New-Item -ItemType Directory -Force $outDir | Out-Null

& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "compile.ps1") -Target unit -RunName $RunName
if ($LASTEXITCODE -ne 0) { Write-Host "Unit: the checks did not compile"; exit 1 }

$floatFile = Join-Path $outDir "floats.txt"
& $Python -I (Join-Path $repo "tests\unit\gen_floats.py") --out $floatFile --n $Floats
if ($LASTEXITCODE -ne 0) { Write-Host "Unit: could not write the float data"; exit 1 }

& (Join-Path $outDir "unit.exe") $floatFile
exit $LASTEXITCODE
