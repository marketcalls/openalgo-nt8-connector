<#
.SYNOPSIS
Runs the strategy-endpoints checks that the shared parity gate cannot express.

.DESCRIPTION
1. Expected-request cases (tests/strategy-endpoints/expected.json): the GET routes of
   Endpoints.cs, which have no Python SDK method to compare with, and the OAStrategy
   results the C# SDK returns where Python raises. The C# parity harness (compiled by
   tools/compile.ps1 with Core, StrategyApi, OAStrategy and Endpoints) runs them against
   tests/parity/mock_server.py; tests/strategy-endpoints/expected_runner.py writes the
   expected side; tests/parity/compare.py compares the two, unchanged.
2. Module checks (tests/strategy-endpoints/ModuleChecks.cs, with
   tests/unit/TinyHttpServer.cs): the webhook guard, tokens and credentials kept out of
   the logs, the ordered queue and close() of OAStrategy, named-argument calls.

Nothing is sent to a real OpenAlgo server: only the mock and loopback test servers are
used. Output goes to tests/out/<RunName>/ (default strategy-endpoints-checks). Exits 0
only when every case and check passes.

.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File tests/strategy-endpoints/run.ps1
#>
param(
	[string]$RunName = "strategy-endpoints-checks",
	[string]$Python = "python"
)

$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$repo = Split-Path -Parent (Split-Path -Parent $here)
$outDir = Join-Path $repo ("tests\out\" + $RunName)
New-Item -ItemType Directory -Force $outDir | Out-Null
$modules = "StrategyApi,OAStrategy,Endpoints"

# --- 1. expected-request cases through the parity harness
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $repo "tools\compile.ps1") -Target harness -Modules $modules -RunName $RunName
if ($LASTEXITCODE -ne 0) { Write-Host "Checks: the harness did not compile"; exit 1 }
$harness = Join-Path $outDir "harness.exe"
$cases = Join-Path $here "expected.json"

$portFile = Join-Path $outDir "mock.port"
if (Test-Path $portFile) { Remove-Item $portFile -Force }
$mockScript = Join-Path $repo "tests\parity\mock_server.py"
$mockProc = Start-Process -FilePath $Python -ArgumentList @("-I", "`"$mockScript`"", "--port-file", "`"$portFile`"") -PassThru -WindowStyle Hidden
$deadline = (Get-Date).AddSeconds(20)
while (-not ((Test-Path $portFile) -and ((Get-Content $portFile -Raw) -match "^\d+$"))) {
	if ((Get-Date) -gt $deadline -or $mockProc.HasExited) { Write-Host "Checks: the mock server did not start"; exit 1 }
	Start-Sleep -Milliseconds 100
}
$port = (Get-Content $portFile -Raw).Trim()
$mockUrl = "http://127.0.0.1:$port"
$key = "parity-test-key-0123456789abcdef"
Write-Host "Mock server: $mockUrl"

$status = 1
try {
	$ErrorActionPreference = "Continue"
	$expOut = Join-Path $outDir "expected-out.json"
	$csOut = Join-Path $outDir "csharp.json"
	& $Python -I (Join-Path $here "expected_runner.py") --mock $mockUrl --key $key --out $expOut $cases
	if ($LASTEXITCODE -ne 0) { Write-Host "Checks: the expected runner failed"; exit 1 }
	& $harness --mock $mockUrl --key $key --out $csOut $cases
	if ($LASTEXITCODE -ne 0) { Write-Host "Checks: the C# harness failed"; exit 1 }
	& $Python -I (Join-Path $repo "tests\parity\compare.py") $expOut $csOut $cases
	$status = $LASTEXITCODE
}
finally {
	try { Invoke-WebRequest -UseBasicParsing -Method Post -Uri "$mockUrl/__mock/shutdown" -TimeoutSec 5 | Out-Null } catch { }
	Start-Sleep -Milliseconds 200
	if (-not $mockProc.HasExited) { Stop-Process -Id $mockProc.Id -Force -ErrorAction SilentlyContinue }
}
if ($status -ne 0) { Write-Host "Checks: expected-request cases failed"; exit 1 }

# --- 2. module checks
$checksRun = $RunName + "-module"
# called in-process: an array passed through "powershell -File" arrives as its first item only
$extra = @((Join-Path $repo "tests\unit\TinyHttpServer.cs"), (Join-Path $here "ModuleChecks.cs"))
& (Join-Path $repo "tools\compile.ps1") -Target none -Modules $modules -RunName $checksRun -Extra $extra
if ($LASTEXITCODE -ne 0) { Write-Host "Checks: the module checks did not compile"; exit 1 }
# -Target none builds a library; build the same sources as an exe here
$csc = Join-Path $env:ProgramFiles "dotnet\sdk\9.0.102\Roslyn\bincore\csc.dll"
$checksDir = Join-Path $repo ("tests\out\" + $checksRun)
$rsp = Join-Path $checksDir "compile.rsp"
if (-not (Test-Path $rsp)) { Write-Host "Checks: the module checks did not compile"; exit 1 }
$lines = Get-Content $rsp | ForEach-Object {
	if ($_ -like "/target:*") { "/target:exe" }
	elseif ($_ -like "/out:*") { "/out:`"" + (Join-Path $checksDir "checks.exe") + "`"" }
	elseif ($_ -like "/doc:*") { "/doc:`"" + (Join-Path $checksDir "checks.xml") + "`"" }
	else { $_ }
}
$exeRsp = Join-Path $checksDir "checks.rsp"
[System.IO.File]::WriteAllLines($exeRsp, $lines)
$ErrorActionPreference = "Continue"
$output = & dotnet $csc /noconfig "@$exeRsp" 2>&1 | ForEach-Object { "$_" }
$diag = @($output | Where-Object { $_ -match "(error|warning)\s+[A-Z]+\d+" })
foreach ($l in $diag) { Write-Host $l }
if ($LASTEXITCODE -ne 0 -or $diag.Count -gt 0) { Write-Host "Checks: the module checks did not compile cleanly"; exit 1 }
& (Join-Path $checksDir "checks.exe")
exit $LASTEXITCODE
