<#
.SYNOPSIS
Builds the release zip dist/OpenAlgo-NT8-v<version>.zip.

.DESCRIPTION
The zip has the layout of a NinjaTrader 8 NinjaScript export archive (the file that
Tools > Export > NinjaScript Add-On writes and Tools > Import > NinjaScript Add-On
reads), with source files, not a compiled DLL:

    Info.xml                              the archive marker NinjaTrader's importer requires
    AddOns/OpenAlgo/Core/*.cs             the SDK core
    AddOns/OpenAlgo/*.cs                  one file per Python module
    AddOns/OpenAlgo/LICENSE.txt           the MIT license
    Strategies/OpenAlgo/*.cs              sample strategies
    Indicators/OpenAlgo/*.cs              sample indicators

Every path is relative to Documents\NinjaTrader 8\bin\Custom, so the same zip also
serves the manual install: extract it and copy the AddOns, Strategies and Indicators
folders into bin\Custom.

Info.xml is written exactly as NinjaTrader 8 writes it (UTF-8 with a byte order mark,
CRLF, two-space indent): <NinjaTrader><Export><Version>...</Version></Export></NinjaTrader>.
The <Agile> element NinjaTrader adds for protected compiled assemblies is left out, as
this archive holds source files only.

Source files are checked (ASCII only) and written with CRLF
line endings, as the NinjaScript Editor saves them. Entries are sorted and carry a fixed
timestamp, so the same sources always give the same zip. The script never touches
Documents\NinjaTrader 8 and never starts NinjaTrader.

.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File tools/package.ps1
#>
param(
	[string]$Version = "",
	[string]$NtVersion = "8.1.9.1",
	[string]$OutDir = ""
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
if ($OutDir -eq "") { $OutDir = Join-Path $repo "dist" }

# --- the SDK version, read from the source (OpenAlgoSdk.Version)
$baseCs = [System.IO.File]::ReadAllText((Join-Path $repo "AddOns\OpenAlgo\Core\Base.cs"))
$m = [regex]::Match($baseCs, 'public const string Version = "([0-9]+\.[0-9]+\.[0-9]+)";')
if (-not $m.Success) { Write-Host "Package: OpenAlgoSdk.Version not found in Core/Base.cs"; exit 1 }
$sdkVersion = $m.Groups[1].Value
if ($Version -eq "") { $Version = $sdkVersion }
if ($Version -ne $sdkVersion) { Write-Host "Package: -Version $Version differs from OpenAlgoSdk.Version $sdkVersion"; exit 1 }
if ($NtVersion -notmatch '^8\.\d+\.\d+\.\d+$') { Write-Host "Package: -NtVersion must look like 8.1.9.1"; exit 1 }

# --- the files, at their bin\Custom paths
$entries = New-Object System.Collections.Generic.List[object]
function Add-Entry([string]$name, [byte[]]$bytes) {
	$entries.Add([pscustomobject]@{ Name = $name; Bytes = $bytes })
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$problems = 0
function Read-Source([string]$path) {
	$text = [System.IO.File]::ReadAllText($path)
	foreach ($ch in $text.ToCharArray()) {
		if ([int]$ch -gt 127) { Write-Host "Package: non-ASCII character in $path"; $script:problems++; break }
	}
	$text = $text.Replace("`r`n", "`n").Replace("`r", "`n").Replace("`n", "`r`n")
	return $utf8NoBom.GetBytes($text)
}

$sources = @()
$sources += Get-ChildItem (Join-Path $repo "AddOns\OpenAlgo\Core") -Filter *.cs | ForEach-Object { @{ Path = $_.FullName; Name = "AddOns/OpenAlgo/Core/" + $_.Name } }
$sources += Get-ChildItem (Join-Path $repo "AddOns\OpenAlgo") -Filter *.cs | ForEach-Object { @{ Path = $_.FullName; Name = "AddOns/OpenAlgo/" + $_.Name } }
$sources += Get-ChildItem (Join-Path $repo "Strategies\OpenAlgo") -Filter *.cs | ForEach-Object { @{ Path = $_.FullName; Name = "Strategies/OpenAlgo/" + $_.Name } }
$sources += Get-ChildItem (Join-Path $repo "Indicators\OpenAlgo") -Filter *.cs | ForEach-Object { @{ Path = $_.FullName; Name = "Indicators/OpenAlgo/" + $_.Name } }
foreach ($s in $sources) { Add-Entry $s.Name (Read-Source $s.Path) }
Add-Entry "AddOns/OpenAlgo/LICENSE.txt" (Read-Source (Join-Path $repo "LICENSE"))
if ($problems -gt 0) { Write-Host "Package: $problems problem(s), no zip written"; exit 1 }

# Info.xml as NinjaTrader 8 writes it
$info = "<?xml version=""1.0"" encoding=""utf-8""?>`r`n<NinjaTrader>`r`n  <Export>`r`n    <Version>$NtVersion</Version>`r`n  </Export>`r`n</NinjaTrader>"
$infoBytes = (New-Object System.Text.UTF8Encoding($true)).GetPreamble() + $utf8NoBom.GetBytes($info)
Add-Entry "Info.xml" $infoBytes

# --- the zip: Info.xml first, then the files in path order, fixed timestamps
Add-Type -AssemblyName System.IO.Compression
New-Item -ItemType Directory -Force $OutDir | Out-Null
$zipPath = Join-Path $OutDir ("OpenAlgo-NT8-v" + $Version + ".zip")
if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
$ordered = @($entries | Where-Object { $_.Name -eq "Info.xml" }) + @($entries | Where-Object { $_.Name -ne "Info.xml" } | Sort-Object Name)
$stamp = New-Object DateTimeOffset(2026, 11, 28, 0, 0, 0, [TimeSpan]::Zero)
$fs = [System.IO.File]::Open($zipPath, [System.IO.FileMode]::CreateNew)
try {
	$zip = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create, $false)
	try {
		foreach ($e in $ordered) {
			$entry = $zip.CreateEntry($e.Name, [System.IO.Compression.CompressionLevel]::Optimal)
			$entry.LastWriteTime = $stamp
			$w = $entry.Open()
			try { $w.Write($e.Bytes, 0, $e.Bytes.Length) } finally { $w.Dispose() }
		}
	} finally { $zip.Dispose() }
} finally { $fs.Dispose() }

# --- read it back and check it
$fs = [System.IO.File]::OpenRead($zipPath)
$bad = 0
try {
	$zip = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Read, $false)
	try {
		$byName = @{}
		foreach ($e in $entries) { $byName[$e.Name] = $e.Bytes }
		if ($zip.Entries.Count -ne $entries.Count) { Write-Host "Package: entry count differs"; $bad++ }
		foreach ($ze in $zip.Entries) {
			if ($ze.FullName.Contains("\")) { Write-Host "Package: backslash in entry name $($ze.FullName)"; $bad++ }
			$ms = New-Object System.IO.MemoryStream
			$r = $ze.Open()
			try { $r.CopyTo($ms) } finally { $r.Dispose() }
			$got = $ms.ToArray()
			$want = $byName[$ze.FullName]
			if ($want -eq $null -or [Convert]::ToBase64String($got) -ne [Convert]::ToBase64String($want)) { Write-Host "Package: content differs for $($ze.FullName)"; $bad++ }
		}
		$infoEntry = $zip.GetEntry("Info.xml")
		$sr = New-Object System.IO.StreamReader($infoEntry.Open())
		try { [xml]$x = $sr.ReadToEnd() } finally { $sr.Dispose() }
		if ($x.NinjaTrader.Export.Version -ne $NtVersion) { Write-Host "Package: Info.xml does not read back"; $bad++ }
	} finally { $zip.Dispose() }
} finally { $fs.Dispose() }
if ($bad -gt 0) { Write-Host "Package: $bad check(s) failed"; exit 1 }

$sha = (Get-FileHash -Algorithm SHA256 $zipPath).Hash.ToLowerInvariant()
$size = (Get-Item $zipPath).Length
Write-Host ("Package: " + $zipPath)
Write-Host ("  " + $entries.Count + " entries, " + $size + " bytes, SHA-256 " + $sha)
Write-Host ("  Info.xml: NinjaTrader export version " + $NtVersion + "; SDK " + $Version)
foreach ($e in $ordered) { Write-Host ("  " + $e.Name + " (" + $e.Bytes.Length + " bytes)") }
exit 0
