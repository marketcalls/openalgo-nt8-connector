<#
.SYNOPSIS
Compiles the SDK Core plus the named module files into a plain .NET Framework 4.8
console (no NinjaTrader), for the parity harness or the unit checks.

.DESCRIPTION
Sources: AddOns/OpenAlgo/Core/*.cs, AddOns/OpenAlgo/<Module>.cs for every module
named with -Modules (or every AddOns/OpenAlgo/*.cs with -Full), and the test entry
point picked with -Target (harness: tests/parity/harness/*.cs, unit: tests/unit/*.cs,
none: a library only). The build defines OPENALGO_NO_NINJATRADER and references only
mscorlib, System, System.Core and System.Net.Http, the subset of NinjaTrader's
NinjaScript references the SDK may use. XML documentation is checked (/doc) as
NinjaTrader's project does, with CS1591 suppressed.

Output goes to tests/out/<RunName>/ so parallel runs never collide. The script
prints every diagnostic and "Result: N errors, M warnings" and exits 0 only when
both are 0.

.EXAMPLE
powershell -File tools/compile.ps1 -Modules Orders
powershell -File tools/compile.ps1 -Modules Orders,Gtt -RunName gtt-check
powershell -File tools/compile.ps1 -Full -Target unit
#>
param(
	[string[]]$Modules = @(),
	[switch]$Full,
	[string]$RunName = "",
	[ValidateSet("harness", "unit", "none")]
	[string]$Target = "harness",
	[string[]]$Extra = @()
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$sdkDir = Join-Path $repo "AddOns\OpenAlgo"

# -Modules a,b arrives as one string when called through powershell -File
$mods = @()
foreach ($m in $Modules) { foreach ($p in ($m -split ",")) { if ($p.Trim() -ne "") { $mods += $p.Trim() } } }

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

# --- sources
$files = New-Object System.Collections.Generic.List[string]
Get-ChildItem (Join-Path $sdkDir "Core") -Filter *.cs | Sort-Object Name | ForEach-Object { $files.Add($_.FullName) }
if ($Full) {
	Get-ChildItem $sdkDir -Filter *.cs | Sort-Object Name | ForEach-Object { $files.Add($_.FullName) }
} else {
	foreach ($m in $mods) {
		$name = $m
		if ($name.ToLower().EndsWith(".cs")) { $name = $name.Substring(0, $name.Length - 3) }
		$match = Get-ChildItem $sdkDir -Filter *.cs | Where-Object { $_.BaseName -ieq $name } | Select-Object -First 1
		if (-not $match) { Write-Host "Unknown module '$m': no AddOns/OpenAlgo/$name.cs"; exit 2 }
		if (-not $files.Contains($match.FullName)) { $files.Add($match.FullName) }
	}
}
$exeName = $Target
if ($Target -eq "harness") {
	Get-ChildItem (Join-Path $repo "tests\parity\harness") -Filter *.cs | Sort-Object Name | ForEach-Object { $files.Add($_.FullName) }
} elseif ($Target -eq "unit") {
	Get-ChildItem (Join-Path $repo "tests\unit") -Filter *.cs | Sort-Object Name | ForEach-Object { $files.Add($_.FullName) }
}
foreach ($e in $Extra) { $files.Add((Resolve-Path $e).Path) }

if ($RunName -eq "") {
	if ($Full) { $RunName = "compile-full-$Target" }
	elseif ($mods.Count -gt 0) { $RunName = "compile-" + (($mods | ForEach-Object { $_.ToLower() }) -join "-") + "-$Target" }
	else { $RunName = "compile-core-$Target" }
}
$outDir = Join-Path $repo ("tests\out\" + $RunName)
New-Item -ItemType Directory -Force $outDir | Out-Null

if ($Target -eq "none") { $out = Join-Path $outDir "OpenAlgo.dll"; $kind = "library" }
else { $out = Join-Path $outDir "$exeName.exe"; $kind = "exe" }
$doc = [System.IO.Path]::ChangeExtension($out, ".xml")

# --- response file
$rsp = New-Object System.Collections.Generic.List[string]
$rsp.Add("/nostdlib+")
$rsp.Add("/nologo")
$rsp.Add("/utf8output")
$rsp.Add("/target:$kind")
$rsp.Add("/platform:x64")
$rsp.Add("/langversion:13.0")
$rsp.Add("/optimize+")
$rsp.Add("/debug:portable")
$rsp.Add("/warn:4")
$rsp.Add("/nowarn:1591")
$rsp.Add("/define:OPENALGO_NO_NINJATRADER")
$rsp.Add("/doc:`"$doc`"")
foreach ($r in @("mscorlib.dll", "System.dll", "System.Core.dll", "System.Net.Http.dll")) {
	$rsp.Add("/reference:`"" + (Join-Path $refDir $r) + "`"")
}
$rsp.Add("/out:`"$out`"")
foreach ($f in $files) { $rsp.Add("`"$f`"") }
$rspPath = Join-Path $outDir "compile.rsp"
[System.IO.File]::WriteAllLines($rspPath, $rsp)

Write-Host ("Compiling " + $files.Count + " files into " + $out)
foreach ($f in $files) { Write-Host ("  " + $f.Substring($repo.Length + 1)) }

$ErrorActionPreference = "Continue"
$output = & dotnet $csc /noconfig "@$rspPath" 2>&1 | ForEach-Object { "$_" }
$errors = 0
$warnings = 0
foreach ($line in $output) {
	if ($line -match "(^|:\s+)error\s+[A-Z]+\d+") { $errors++; Write-Host $line }
	elseif ($line -match "(^|:\s+)warning\s+[A-Z]+\d+") { $warnings++; Write-Host $line }
	elseif ($line.Trim() -ne "") { Write-Host $line }
}
if ($LASTEXITCODE -ne 0 -and $errors -eq 0) { $errors = 1 }
Write-Host "Result: $errors errors, $warnings warnings"
if ($errors -eq 0 -and $warnings -eq 0) {
	Write-Host "Output: $out"
	exit 0
}
exit 1
