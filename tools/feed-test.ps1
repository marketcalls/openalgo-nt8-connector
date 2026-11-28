<#
.SYNOPSIS
Runs the WebSocket feed scenario through Python openalgo 2.4.1 and through the C# SDK
against a local mock WebSocket server, and compares everything both sent and received.

.DESCRIPTION
1. Compiles the C# scenario driver (tests/feed/*.cs) with AddOns/OpenAlgo/Core/*.cs and
   AddOns/OpenAlgo/Feed.cs into a .NET Framework 4.8 console, with the flags of
   tools/compile.ps1 (OPENALGO_NO_NINJATRADER, LangVersion 13, x64, /doc, warning
   level 4). Any error or warning fails the run.
2. Starts tests/feed/ws_mock.py (python -I, the websockets package) on free loopback
   ports: a WebSocket port, a control port, and a port with no listener.
3. Runs tests/feed/py_driver.py (the published openalgo 2.4.1) and the C# driver over
   the same scenario: subscribe before connecting, connect, subscribe every mode, ticks,
   a failing callback, a frame that is not JSON, server errors, the server closing the
   connection (1012), reconnect and replay, unsubscribe, the connection lost without a
   close frame, reconnect and replay, disconnect, a second session, the edge frames,
   a wrong API key, a port with no listener. The C# driver then runs its own checks
   (the NinjaTrader safety guard, close(), connect_async, hooks that throw, the error
   log rate limit, the replay deadline, the API key never logged).
4. Compares the two outputs with tests/feed/compare_feed.py and stops the mock.

Nothing is sent to a real OpenAlgo server. Output goes to tests/out/<RunName>/
(default feed-test). Exits 0 only when everything matches.

.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File tools/feed-test.ps1
#>
param(
	[string]$RunName = "feed-test",
	[string]$Python = "python"
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $repo ("tests\out\" + $RunName)
New-Item -ItemType Directory -Force $outDir | Out-Null

# --- 1. compile the C# driver
$csc = Join-Path $env:ProgramFiles "dotnet\sdk\9.0.102\Roslyn\bincore\csc.dll"
if (-not (Test-Path $csc)) {
	$found = Get-ChildItem (Join-Path $env:ProgramFiles "dotnet\sdk") -Directory -ErrorAction SilentlyContinue |
		Sort-Object Name -Descending |
		ForEach-Object { Join-Path $_.FullName "Roslyn\bincore\csc.dll" } |
		Where-Object { Test-Path $_ } | Select-Object -First 1
	if (-not $found) { Write-Host "csc.dll not found under $env:ProgramFiles\dotnet\sdk"; exit 2 }
	$csc = $found
}
$refDir = Join-Path ${env:ProgramFiles(x86)} "Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8"
if (-not (Test-Path $refDir)) { Write-Host ".NET Framework 4.8 reference assemblies not found at $refDir"; exit 2 }

$files = New-Object System.Collections.Generic.List[string]
Get-ChildItem (Join-Path $repo "AddOns\OpenAlgo\Core") -Filter *.cs | Sort-Object Name | ForEach-Object { $files.Add($_.FullName) }
$files.Add((Join-Path $repo "AddOns\OpenAlgo\Feed.cs"))
Get-ChildItem (Join-Path $repo "tests\feed") -Filter *.cs | Sort-Object Name | ForEach-Object { $files.Add($_.FullName) }

$exe = Join-Path $outDir "feeddriver.exe"
$doc = Join-Path $outDir "feeddriver.xml"
$rsp = New-Object System.Collections.Generic.List[string]
foreach ($o in @("/nostdlib+", "/nologo", "/utf8output", "/target:exe", "/platform:x64", "/langversion:13.0", "/optimize+",
		"/debug:portable", "/warn:4", "/nowarn:1591", "/define:OPENALGO_NO_NINJATRADER")) { $rsp.Add($o) }
$rsp.Add("/doc:`"$doc`"")
foreach ($r in @("mscorlib.dll", "System.dll", "System.Core.dll", "System.Net.Http.dll")) {
	$rsp.Add("/reference:`"" + (Join-Path $refDir $r) + "`"")
}
$rsp.Add("/out:`"$exe`"")
foreach ($f in $files) { $rsp.Add("`"$f`"") }
$rspPath = Join-Path $outDir "compile.rsp"
[System.IO.File]::WriteAllLines($rspPath, $rsp)

Write-Host ("Compiling " + $files.Count + " files into " + $exe)
foreach ($f in $files) { Write-Host ("  " + $f.Substring($repo.Length + 1)) }
$ErrorActionPreference = "Continue"
$output = & dotnet $csc /noconfig "@$rspPath" 2>&1 | ForEach-Object { "$_" }
$cscExit = $LASTEXITCODE
$errors = 0
$warnings = 0
foreach ($line in $output) {
	if ($line -match "(^|:\s+)error\s+[A-Z]+\d+") { $errors++; Write-Host $line }
	elseif ($line -match "(^|:\s+)warning\s+[A-Z]+\d+") { $warnings++; Write-Host $line }
	elseif ($line.Trim() -ne "") { Write-Host $line }
}
if ($cscExit -ne 0 -and $errors -eq 0) { $errors = 1 }
Write-Host "Result: $errors errors, $warnings warnings"
if ($errors -ne 0 -or $warnings -ne 0) { Write-Host "Feed test: the driver did not compile cleanly"; exit 1 }

# --- 2. start the mock
$key = "feed-test-key-0123456789abcdef"
$portFile = Join-Path $outDir "ports.json"
if (Test-Path $portFile) { Remove-Item $portFile -Force }
$mockScript = Join-Path $repo "tests\feed\ws_mock.py"
$mockLog = Join-Path $outDir "mock.log"
$mockErr = Join-Path $outDir "mock.err.log"
$mockProc = Start-Process -FilePath $Python -ArgumentList @("-I", "`"$mockScript`"", "--key", $key, "--port-file", "`"$portFile`"") `
	-PassThru -WindowStyle Hidden -RedirectStandardOutput $mockLog -RedirectStandardError $mockErr
$deadline = (Get-Date).AddSeconds(20)
$ports = $null
while ($true) {
	if (Test-Path $portFile) {
		try { $ports = Get-Content $portFile -Raw | ConvertFrom-Json } catch { $ports = $null }
		if ($ports -and $ports.ws) { break }
	}
	if ((Get-Date) -gt $deadline -or $mockProc.HasExited) { Write-Host "Feed test: the mock server did not start (see $mockErr)"; exit 1 }
	Start-Sleep -Milliseconds 100
}
$wsUrl = "ws://127.0.0.1:" + $ports.ws
$controlUrl = "http://127.0.0.1:" + $ports.control
Write-Host "Mock WebSocket server: $wsUrl (control $controlUrl, no listener on port $($ports.closed))"

$status = 1
try {
	$pyOut = Join-Path $outDir "python.json"
	$csOut = Join-Path $outDir "csharp.json"
	& $Python -I (Join-Path $repo "tests\feed\py_driver.py") --ws $wsUrl --control $controlUrl --closed-port $ports.closed --key $key --out $pyOut
	if ($LASTEXITCODE -ne 0) { Write-Host "Feed test: the Python driver failed"; exit 1 }
	& $exe --ws $wsUrl --control $controlUrl --closed-port $ports.closed --key $key --out $csOut
	if ($LASTEXITCODE -ne 0) { Write-Host "Feed test: the C# driver failed"; exit 1 }
	& $Python -I (Join-Path $repo "tests\feed\compare_feed.py") $pyOut $csOut
	$status = $LASTEXITCODE
}
finally {
	try { Invoke-WebRequest -UseBasicParsing -Method Post -Uri "$controlUrl/shutdown" -Body "{}" -ContentType "application/json" -TimeoutSec 5 | Out-Null } catch { }
	Start-Sleep -Milliseconds 300
	if (-not $mockProc.HasExited) { Stop-Process -Id $mockProc.Id -Force -ErrorAction SilentlyContinue }
}
exit $status
