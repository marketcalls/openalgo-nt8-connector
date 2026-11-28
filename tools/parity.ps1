<#
.SYNOPSIS
Runs the parity cases of the named modules through Python openalgo 2.4.1 and through
the C# SDK against a local mock server, and compares what each side sent.

.DESCRIPTION
1. Compiles the C# harness with Core and the named modules (tools/compile.ps1).
2. Starts tests/parity/mock_server.py on a free 127.0.0.1 port.
3. Runs tests/parity/run_python.py (python -I, the published openalgo 2.4.1) and the
   C# harness over tests/parity/cases/core.json plus tests/parity/cases/<module>.json
   for every module (lower-case file name, e.g. Orders -> orders.json).
4. Compares them with tests/parity/compare.py and stops the mock.

Nothing is ever sent to a real OpenAlgo server. Output goes to
tests/out/<RunName>/ (default parity-<modules>). Exits 0 only when every case is
identical.

.EXAMPLE
powershell -File tools/parity.ps1 -Modules Orders
powershell -File tools/parity.ps1 -Modules Orders,Gtt
#>
param(
	[string[]]$Modules = @(),
	[switch]$Full,
	[string]$RunName = "",
	[string]$Python = "python"
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot

$mods = @()
foreach ($m in $Modules) { foreach ($p in ($m -split ",")) { if ($p.Trim() -ne "") { $mods += $p.Trim() } } }
if ($Full) {
	$mods = @(Get-ChildItem (Join-Path $repo "AddOns\OpenAlgo") -Filter *.cs | ForEach-Object { $_.BaseName })
}
if ($RunName -eq "") {
	if ($Full) { $RunName = "parity-full" }
	elseif ($mods.Count -gt 0) { $RunName = "parity-" + (($mods | ForEach-Object { $_.ToLower() }) -join "-") }
	else { $RunName = "parity-core" }
}
$outDir = Join-Path $repo ("tests\out\" + $RunName)
New-Item -ItemType Directory -Force $outDir | Out-Null

# --- case files
$caseDir = Join-Path $repo "tests\parity\cases"
$cases = New-Object System.Collections.Generic.List[string]
$core = Join-Path $caseDir "core.json"
if (Test-Path $core) { $cases.Add($core) }
foreach ($m in $mods) {
	$f = Join-Path $caseDir ($m.ToLower() + ".json")
	if (Test-Path $f) { $cases.Add($f) }
	elseif (-not $Full) { Write-Host "No case file for module $m ($f)"; exit 2 }
}

# --- compile the harness
$compileArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $PSScriptRoot "compile.ps1"), "-Target", "harness", "-RunName", $RunName)
if ($Full) { $compileArgs += "-Full" } elseif ($mods.Count -gt 0) { $compileArgs += @("-Modules", ($mods -join ",")) }
& powershell @compileArgs
if ($LASTEXITCODE -ne 0) { Write-Host "Parity: the harness did not compile"; exit 1 }
$harness = Join-Path $outDir "harness.exe"

# --- start the mock
$portFile = Join-Path $outDir "mock.port"
if (Test-Path $portFile) { Remove-Item $portFile -Force }
$mockScript = Join-Path $repo "tests\parity\mock_server.py"
$mockProc = Start-Process -FilePath $Python -ArgumentList @("-I", "`"$mockScript`"", "--port-file", "`"$portFile`"") -PassThru -WindowStyle Hidden
$deadline = (Get-Date).AddSeconds(20)
while (-not ((Test-Path $portFile) -and ((Get-Content $portFile -Raw) -match "^\d+$"))) {
	if ((Get-Date) -gt $deadline -or $mockProc.HasExited) { Write-Host "Parity: the mock server did not start"; exit 1 }
	Start-Sleep -Milliseconds 100
}
$port = (Get-Content $portFile -Raw).Trim()
$mockUrl = "http://127.0.0.1:$port"
$key = "parity-test-key-0123456789abcdef"
Write-Host "Mock server: $mockUrl"

$status = 1
try {
	$ErrorActionPreference = "Continue"
	$pyOut = Join-Path $outDir "python.json"
	$csOut = Join-Path $outDir "csharp.json"
	& $Python -I (Join-Path $repo "tests\parity\run_python.py") --mock $mockUrl --key $key --out $pyOut @cases
	if ($LASTEXITCODE -ne 0) { Write-Host "Parity: the Python runner failed"; exit 1 }
	& $harness --mock $mockUrl --key $key --out $csOut @cases
	if ($LASTEXITCODE -ne 0) { Write-Host "Parity: the C# harness failed"; exit 1 }
	& $Python -I (Join-Path $repo "tests\parity\compare.py") $pyOut $csOut @cases
	$status = $LASTEXITCODE
}
finally {
	try { Invoke-WebRequest -UseBasicParsing -Method Post -Uri "$mockUrl/__mock/shutdown" -TimeoutSec 5 | Out-Null } catch { }
	Start-Sleep -Milliseconds 200
	if (-not $mockProc.HasExited) { Stop-Process -Id $mockProc.Id -Force -ErrorAction SilentlyContinue }
}
exit $status
