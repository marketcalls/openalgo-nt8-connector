<#
.SYNOPSIS
Compiles the SDK the way NinjaTrader 8 compiles NinjaScript, in a copy of the user's
bin\Custom folder, and reports the diagnostics of the repository's files separately.

.DESCRIPTION
1. Copies the NinjaScript sources of Documents\NinjaTrader 8\bin\Custom (*.cs, the
   csproj, *.resx, AdditionalReferences.txt; no build outputs, and no existing
   AddOns\OpenAlgo, Strategies\OpenAlgo or Indicators\OpenAlgo folder) into
   tests/out/nt-<RunName>/Custom. The original folder is only read, never written.
2. Adds the repository's files at their install paths: AddOns/OpenAlgo/Core/*.cs and
   the modules named with -Modules (every AddOns/OpenAlgo/*.cs with -Full), plus
   Strategies/OpenAlgo/*.cs and Indicators/OpenAlgo/*.cs with -Full or -Samples.
3. Compiles every .cs file of the copy into one NinjaTrader.Custom.dll, as NinjaTrader
   does, with the NinjaScript references NinjaTrader keeps in Documents\NinjaTrader
   8\Config.xml (<References>), and the LangVersion, PlatformTarget and NoWarn of
   NinjaTrader.Custom.csproj. XML documentation is generated, as the csproj does, so
   malformed doc comments are reported. The output stays inside the copy.
4. Prints the diagnostics of OUR files (AddOns/OpenAlgo, Strategies/OpenAlgo,
   Indicators/OpenAlgo) in full, and only counts those of the user's own files. A
   diagnostic belongs to the file named at the start of its line (csc prints files
   under its working directory with a relative path; both forms are resolved).
   CS0436 warnings in our files that say a NinjaScript type (Strategy, Indicator, EMA,
   ...) "conflicts with the imported type" come from referenced assemblies that carry
   their own copies of those types: NinjaTrader's own NinjaTrader.Vendor.dll and
   compiled third-party add-ons. Every NinjaScript file that uses those types gets them,
   NinjaTrader's own @ scripts included (they are counted with the user's files). They
   are listed in full under their own heading and not counted in "Result (our files)".

-Clean builds against a NinjaTrader installation without third-party add-ons: only
NinjaTrader's own scripts are copied (the @-prefixed files, AssemblyInfo.cs,
NinjaTrader.Vendor.cs, Resource.Designer.cs, ResourceEnumConverter.cs, the resx files
and the csproj), and references that point into Documents\NinjaTrader 8\bin\Custom
(third-party DLLs) are left out, except NinjaTrader.Vendor.dll.

Exit code: 0 when our files have 0 errors and 0 warnings and the whole compile
succeeds; 1 when our files have diagnostics; 3 when only the user's own files fail.

.EXAMPLE
powershell -File tools/nt-compile.ps1 -Modules Orders
powershell -File tools/nt-compile.ps1 -Full
powershell -File tools/nt-compile.ps1 -Full -Clean
#>
param(
	[string[]]$Modules = @(),
	[switch]$Full,
	[switch]$Samples,
	[switch]$Clean,
	[string]$RunName = ""
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$sdkDir = Join-Path $repo "AddOns\OpenAlgo"

$mods = @()
foreach ($m in $Modules) { foreach ($p in ($m -split ",")) { if ($p.Trim() -ne "") { $mods += $p.Trim() } } }
if ($RunName -eq "") {
	if ($Full) { $RunName = "full" }
	elseif ($mods.Count -gt 0) { $RunName = (($mods | ForEach-Object { $_.ToLower() }) -join "-") }
	else { $RunName = "core" }
	if ($Samples -and -not $Full) { $RunName += "-samples" }
	if ($Clean) { $RunName += "-clean" }
}
# NinjaTrader's own files outside the @-prefixed scripts (kept by -Clean)
$ntOwnRoot = @("AssemblyInfo.cs", "NinjaTrader.Vendor.cs", "Resource.Designer.cs", "ResourceEnumConverter.cs")

$docs = [Environment]::GetFolderPath("MyDocuments")
$ntUser = Join-Path $docs "NinjaTrader 8"
$custom = Join-Path $ntUser "bin\Custom"
$ntProgram = Join-Path $env:ProgramFiles "NinjaTrader 8"
if (-not (Test-Path (Join-Path $custom "NinjaTrader.Custom.csproj"))) { Write-Host "NinjaScript folder not found: $custom"; exit 2 }
if (-not (Test-Path (Join-Path $ntProgram "bin\NinjaTrader.Core.dll"))) { Write-Host "NinjaTrader 8 not found: $ntProgram"; exit 2 }

$csc = Join-Path $env:ProgramFiles "dotnet\sdk\9.0.102\Roslyn\bincore\csc.dll"
if (-not (Test-Path $csc)) {
	$found = Get-ChildItem (Join-Path $env:ProgramFiles "dotnet\sdk") -Directory -ErrorAction SilentlyContinue |
		Sort-Object Name -Descending |
		ForEach-Object { Join-Path $_.FullName "Roslyn\bincore\csc.dll" } |
		Where-Object { Test-Path $_ } | Select-Object -First 1
	if (-not $found) { Write-Host "csc.dll not found under $env:ProgramFiles\dotnet\sdk"; exit 2 }
	$csc = $found
}

$work = Join-Path $repo ("tests\out\nt-" + $RunName)
$copy = Join-Path $work "Custom"
$outDir = Join-Path $work "out"
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force $copy | Out-Null
New-Item -ItemType Directory -Force $outDir | Out-Null

# --- 1. copy the user's NinjaScript sources (read only)
$skipDirs = @("obj", "bin", "AddOns\OpenAlgo", "Strategies\OpenAlgo", "Indicators\OpenAlgo")
$copied = 0
Get-ChildItem $custom -Recurse -File | ForEach-Object {
	$rel = $_.FullName.Substring($custom.Length + 1)
	foreach ($d in $skipDirs) { if ($rel.StartsWith($d + "\", [StringComparison]::OrdinalIgnoreCase)) { return } }
	$ext = $_.Extension.ToLower()
	if ($Clean -and $ext -eq ".cs" -and -not ($_.Name.StartsWith("@") -or ($rel -eq $_.Name -and $ntOwnRoot -contains $_.Name))) { return }
	if ($Clean -and $_.Name -ieq "AdditionalReferences.txt") { return }
	if ($ext -eq ".cs" -or $ext -eq ".csproj" -or $ext -eq ".resx" -or $_.Name -ieq "AdditionalReferences.txt") {
		$dest = Join-Path $copy $rel
		$destDir = Split-Path -Parent $dest
		if (-not (Test-Path $destDir)) { New-Item -ItemType Directory -Force $destDir | Out-Null }
		Copy-Item -LiteralPath $_.FullName -Destination $dest
		$copied++
	}
}
Write-Host "Copied $copied NinjaScript source files from $custom"

# --- 2. add the repository's files
$ours = New-Object System.Collections.Generic.List[string]
function Add-Ours([string]$src, [string]$relDest) {
	$dest = Join-Path $copy $relDest
	$destDir = Split-Path -Parent $dest
	if (-not (Test-Path $destDir)) { New-Item -ItemType Directory -Force $destDir | Out-Null }
	Copy-Item -LiteralPath $src -Destination $dest
	$ours.Add($relDest)
}
Get-ChildItem (Join-Path $sdkDir "Core") -Filter *.cs | Sort-Object Name | ForEach-Object { Add-Ours $_.FullName ("AddOns\OpenAlgo\Core\" + $_.Name) }
if ($Full) {
	Get-ChildItem $sdkDir -Filter *.cs | Sort-Object Name | ForEach-Object { Add-Ours $_.FullName ("AddOns\OpenAlgo\" + $_.Name) }
} else {
	foreach ($m in $mods) {
		$name = $m
		if ($name.ToLower().EndsWith(".cs")) { $name = $name.Substring(0, $name.Length - 3) }
		$match = Get-ChildItem $sdkDir -Filter *.cs | Where-Object { $_.BaseName -ieq $name } | Select-Object -First 1
		if (-not $match) { Write-Host "Unknown module '$m': no AddOns/OpenAlgo/$name.cs"; exit 2 }
		Add-Ours $match.FullName ("AddOns\OpenAlgo\" + $match.Name)
	}
}
if ($Full -or $Samples) {
	foreach ($kind in @("Strategies", "Indicators")) {
		$dir = Join-Path $repo "$kind\OpenAlgo"
		if (Test-Path $dir) {
			Get-ChildItem $dir -Filter *.cs | Sort-Object Name | ForEach-Object { Add-Ours $_.FullName ("$kind\OpenAlgo\" + $_.Name) }
		}
	}
}
Write-Host ("Added " + $ours.Count + " repository files:")
foreach ($o in $ours) { Write-Host "  $o" }

# --- 3. compile settings from the csproj and NinjaTrader's reference list
[xml]$proj = Get-Content -Raw -LiteralPath (Join-Path $copy "NinjaTrader.Custom.csproj")
$langVersion = "13.0"
$platform = "x64"
$noWarn = "1591"
foreach ($pg in $proj.Project.PropertyGroup) {
	if ($pg.LangVersion) { $langVersion = "$($pg.LangVersion)".Trim() }
	if ($pg.PlatformTarget) { $platform = "$($pg.PlatformTarget)".Trim() }
	if ($pg.NoWarn) { $noWarn = "$($pg.NoWarn)".Trim() }
}

$fw64 = Join-Path $env:windir "Microsoft.NET\Framework64\v4.0.30319"
$fw32 = Join-Path $env:windir "Microsoft.NET\Framework\v4.0.30319"
$refNames = @()
$configXml = Join-Path $ntUser "Config.xml"
if (Test-Path $configXml) {
	$text = [System.IO.File]::ReadAllText($configXml)
	$m = [regex]::Match($text, "<References>(.*?)</References>", [System.Text.RegularExpressions.RegexOptions]::Singleline)
	if ($m.Success) {
		$refNames = @([regex]::Matches($m.Groups[1].Value, "<string>([^<]+)</string>") | ForEach-Object { [System.Net.WebUtility]::HtmlDecode($_.Groups[1].Value) })
	}
}
if ($refNames.Count -eq 0) {
	Write-Host "No <References> in $configXml; using NinjaTrader's default list"
	$refNames = @("$fw64\mscorlib.dll", "System.dll", "System.ComponentModel.DataAnnotations.dll", "System.Core.dll",
		"System.Net.Http.dll", "System.Web.Extensions.dll", "System.Windows.Forms.dll", "System.Xaml.dll", "System.Xml.dll",
		"System.Xml.Linq.dll", "Microsoft.CSharp.dll", "*ProgramFiles*\NinjaTrader 8\bin\InfragisticsWPF.DataPresenter.dll",
		"*ProgramFiles*\NinjaTrader 8\bin\Infralution.Localization.Wpf.dll", "*ProgramFiles*\NinjaTrader 8\bin\NinjaTrader.Core.dll",
		"*ProgramFiles*\NinjaTrader 8\bin\NinjaTrader.Gui.dll", "*ProgramFiles*\NinjaTrader 8\bin\SharpDX.dll",
		"*ProgramFiles*\NinjaTrader 8\bin\SharpDX.Direct2D1.dll", "*ProgramFiles*\NinjaTrader 8\bin\SharpDX.DXGI.dll",
		"*ProgramFiles*\NinjaTrader 8\bin\System.Text.Json.dll", "*ProgramFiles*\NinjaTrader 8\bin\System.Memory.dll",
		"*Windows*\Microsoft.NET\Framework64\v4.0.30319\System.Drawing.dll",
		"$fw32\WPF\WindowsBase.dll", "$fw32\WPF\PresentationCore.dll", "$fw32\WPF\PresentationFramework.dll", "$fw32\WPF\UIAutomationProvider.dll")
}
$refs = New-Object System.Collections.Generic.List[string]
foreach ($r in $refNames) {
	if ($Clean -and $r.StartsWith("*MyDocuments*", [StringComparison]::OrdinalIgnoreCase) -and -not $r.EndsWith("\NinjaTrader.Vendor.dll", [StringComparison]::OrdinalIgnoreCase)) {
		Write-Host "Clean build: third-party reference left out: $r"
		continue
	}
	$p = $r.Replace("*ProgramFiles*", $env:ProgramFiles).Replace("*MyDocuments*", $docs).Replace("*Windows*", $env:windir)
	if (-not [System.IO.Path]::IsPathRooted($p)) {
		$cands = @((Join-Path $fw64 $p), (Join-Path (Join-Path $fw64 "WPF") $p), (Join-Path $ntProgram ("bin\" + $p)), (Join-Path $custom $p))
		$p = $cands | Where-Object { Test-Path $_ } | Select-Object -First 1
		if (-not $p) { Write-Host "Reference not found, skipped: $r"; continue }
	}
	if (-not (Test-Path $p)) { Write-Host "Reference not found, skipped: $r"; continue }
	if (-not $refs.Contains($p)) { $refs.Add($p) }
}
Write-Host ("References: " + $refs.Count + " (from " + $(if (Test-Path $configXml) { "Config.xml" } else { "defaults" }) + "), LangVersion $langVersion, platform $platform, NoWarn $noWarn")

# --- compile every .cs file of the copy
$sources = Get-ChildItem $copy -Recurse -Filter *.cs | Where-Object {
	$rel = $_.FullName.Substring($copy.Length + 1)
	-not ($rel.StartsWith("obj\", [StringComparison]::OrdinalIgnoreCase) -or $rel.StartsWith("bin\", [StringComparison]::OrdinalIgnoreCase))
} | ForEach-Object { $_.FullName }
$dll = Join-Path $outDir "NinjaTrader.Custom.dll"
$rsp = New-Object System.Collections.Generic.List[string]
$rsp.Add("/nostdlib+")
$rsp.Add("/nologo")
$rsp.Add("/utf8output")
$rsp.Add("/target:library")
$rsp.Add("/platform:$platform")
$rsp.Add("/langversion:$langVersion")
$rsp.Add("/unsafe+")
$rsp.Add("/warn:4")
$rsp.Add("/debug:portable")
$rsp.Add("/nowarn:" + ($noWarn -replace ";", ","))
$rsp.Add("/doc:`"" + (Join-Path $outDir "NinjaTrader.Custom.xml") + "`"")
$rsp.Add("/out:`"$dll`"")
foreach ($r in $refs) { $rsp.Add("/reference:`"$r`"") }
foreach ($s in $sources) { $rsp.Add("`"$s`"") }
$rspPath = Join-Path $work "nt-compile.rsp"
[System.IO.File]::WriteAllLines($rspPath, $rsp)
Write-Host ("Compiling " + @($sources).Count + " files into $dll")

$ErrorActionPreference = "Continue"
# csc prints a file under its working directory relative to it, any other one in full
$cscCwd = (Get-Location).ProviderPath
$output = & dotnet $csc /noconfig "@$rspPath" 2>&1 | ForEach-Object { "$_" }
$exit = $LASTEXITCODE
# a fault in the classification below must fail the run, never report a clean result
$ErrorActionPreference = "Stop"

$ourPrefixes = @("AddOns\OpenAlgo\", "Strategies\OpenAlgo\", "Indicators\OpenAlgo\")
$ourErr = New-Object System.Collections.Generic.List[string]
$ourWarn = New-Object System.Collections.Generic.List[string]
$ourEnv = New-Object System.Collections.Generic.List[string]
$otherErr = New-Object System.Collections.Generic.List[string]
$otherWarn = New-Object System.Collections.Generic.List[string]
$generalErr = New-Object System.Collections.Generic.List[string]
$generalWarn = New-Object System.Collections.Generic.List[string]
$copyPrefix = $copy.TrimEnd("\") + "\"
foreach ($line in $output) {
	$isErr = $line -match "(^|:\s+)error\s+[A-Z]+\d+"
	$isWarn = $line -match "(^|:\s+)warning\s+[A-Z]+\d+"
	if (-not ($isErr -or $isWarn)) { continue }
	# readable text: paths inside the copy are shown relative to it
	$text = $line.Replace($copyPrefix, "")
	$m = [regex]::Match($line, "^(?<file>.+?)\(\d+,\d+(,\d+,\d+)?\):\s+(error|warning)\s+[A-Z]+\d+")
	$diagPath = $null
	if ($m.Success) {
		$file = $m.Groups["file"].Value
		try {
			if (-not [System.IO.Path]::IsPathRooted($file)) { $file = Join-Path $cscCwd $file }
			$diagPath = [System.IO.Path]::GetFullPath($file)
		} catch { $diagPath = $null }
	}
	if ($diagPath -ne $null -and $diagPath.StartsWith($copyPrefix, [StringComparison]::OrdinalIgnoreCase)) {
		$rel = $diagPath.Substring($copyPrefix.Length)
		$text = $rel + $line.Substring($m.Groups["file"].Length).Replace($copyPrefix, "")
		$isOurs = $false
		foreach ($p in $ourPrefixes) { if ($rel.StartsWith($p, [StringComparison]::OrdinalIgnoreCase)) { $isOurs = $true } }
		if ($isOurs) {
			if ($isErr) { $ourErr.Add($text) }
			elseif ($line -match "warning CS0436:" -and $line -match "conflicts with the imported type") { $ourEnv.Add($text) }
			else { $ourWarn.Add($text) }
		}
		else { if ($isErr) { $otherErr.Add($text) } else { $otherWarn.Add($text) } }
	} else {
		if ($isErr) { $generalErr.Add($text) } else { $generalWarn.Add($text) }
	}
}

Write-Host ""
Write-Host "Our files (AddOns/OpenAlgo, Strategies/OpenAlgo, Indicators/OpenAlgo):"
foreach ($l in $ourErr) { Write-Host "  $l" }
foreach ($l in $ourWarn) { Write-Host "  $l" }
if ($ourEnv.Count -gt 0) {
	Write-Host ("Our files, CS0436 conflicts with copies of NinjaScript types inside referenced assemblies (NinjaTrader.Vendor.dll, compiled add-ons); NinjaTrader's own scripts get the same warnings (" + $ourEnv.Count + ", not counted below):")
	foreach ($l in $ourEnv) { Write-Host "  $l" }
}
Write-Host ("Result (our files): " + $ourErr.Count + " errors, " + $ourWarn.Count + " warnings" + $(if ($ourEnv.Count -gt 0) { " (plus " + $ourEnv.Count + " CS0436 conflicts with referenced assemblies, listed above)" } else { "" }))
Write-Host ""
Write-Host ("User's own files (not changed, not ours): " + $otherErr.Count + " errors, " + $otherWarn.Count + " warnings")
foreach ($l in ($otherErr | Select-Object -First 20)) { Write-Host "  $l" }
if ($generalErr.Count + $generalWarn.Count -gt 0) {
	Write-Host ("Compiler and reference diagnostics: " + $generalErr.Count + " errors, " + $generalWarn.Count + " warnings")
	foreach ($l in ($generalErr + $generalWarn | Select-Object -First 10)) { Write-Host "  $l" }
}
if ($exit -eq 0) { Write-Host "Build: NinjaTrader.Custom.dll compiled ($dll)" } else { Write-Host "Build: failed" }

if ($ourErr.Count -gt 0 -or $ourWarn.Count -gt 0) { exit 1 }
if ($exit -ne 0) { exit 3 }
exit 0
