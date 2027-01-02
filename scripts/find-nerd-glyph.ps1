# find-nerd-glyph — look up verified Nerd Font codepoints by glyph-name keyword.
#
# Searches the checked-in FiraCode Nerd Font Mono .ttf directly (cmap format 4 +
# format 12 for codepoints, post format 2.0 for glyph names), so every result is
# guaranteed present in the embedded font — no hallucinated codepoints.
#
# Usage:
#   ./scripts/find-nerd-glyph.ps1 <keyword> [-FontPath <path-to-ttf>]
#
# Selection order still applies (README §3.2): prefer ui:FASymbolIcon for
# universal UX actions; use NerdGlyph/NerdIcon for domain-specific glyphs.
# New NerdGlyph members must come from this script's output — the
# NerdGlyphFontCoverageTests guardrail fails CI on unmapped codepoints.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string] $Keyword,

    [string] $FontPath
)

$scriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Definition }
if (-not $FontPath) {
    $FontPath = Join-Path $scriptDir '..\source\Percolator.Desktop\Assets\Fonts\FiraCodeNerdFontPropo-Regular.ttf'
}

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$bytes = [IO.File]::ReadAllBytes((Resolve-Path $FontPath).Path)

function U16([int] $o) { [BitConverter]::ToUInt16($bytes[$o..($o + 1)][1..0], 0) }
function U32([int] $o) { [BitConverter]::ToUInt32($bytes[$o..($o + 3)][3..0], 0) }
function I16([int] $o) { [BitConverter]::ToInt16($bytes[$o..($o + 1)][1..0], 0) }

# --- table directory ---
$tableCount = U16 4
$tables = @{}
foreach ($i in 0..($tableCount - 1)) {
    $o = 12 + $i * 16
    $tables[[Text.Encoding]::ASCII.GetString($bytes, $o, 4)] = @{ Off = [int](U32 ($o + 8)); Len = [int](U32 ($o + 12)) }
}
foreach ($t in 'cmap', 'post') {
    if (-not $tables.ContainsKey($t)) { throw "Font has no '$t' table" }
}

# --- cmap: codepoint -> glyphId (format 4 + format 12) ---
$cmapOff = $tables['cmap'].Off
$subtableCount = U16 ($cmapOff + 2)
$codepointToGlyph = [System.Collections.Generic.Dictionary[int, int]]::new()

foreach ($i in 0..($subtableCount - 1)) {
    $r = $cmapOff + 4 + $i * 8
    $sub = $cmapOff + [int](U32 ($r + 4))
    $format = U16 $sub

    if ($format -eq 4) {
        $segCount = (U16 ($sub + 6)) / 2
        $endBase = $sub + 14
        $startBase = $endBase + 2 * $segCount + 2
        $deltaBase = $startBase + 2 * $segCount
        $roBase = $deltaBase + 2 * $segCount
        for ($s = 0; $s -lt $segCount; $s++) {
            $end = [int](U16 ($endBase + 2 * $s))
            $start = [int](U16 ($startBase + 2 * $s))
            $delta = [int](I16 ($deltaBase + 2 * $s))
            $ro = [int](U16 ($roBase + 2 * $s))
            for ($c = $start; $c -le $end -and $c -ne 0xFFFF; $c++) {
                if ($ro -eq 0) {
                    $gid = ($c + $delta) -band 0xFFFF
                }
                else {
                    $addr = $roBase + 2 * $s + $ro + 2 * ($c - $start)
                    if ($addr + 2 -gt $bytes.Length) { continue }
                    $gid = [int](U16 $addr)
                    if ($gid -ne 0) { $gid = ($gid + $delta) -band 0xFFFF }
                }
                if ($gid -ne 0 -and -not $codepointToGlyph.ContainsKey($c)) {
                    $codepointToGlyph[$c] = $gid
                }
            }
        }
    }
    elseif ($format -eq 12) {
        $groupCount = [int](U32 ($sub + 12))
        for ($g = 0; $g -lt $groupCount; $g++) {
            $go = $sub + 16 + $g * 12
            $startChar = [int64](U32 $go)
            $endChar = [int64](U32 ($go + 4))
            $startGlyph = [int64](U32 ($go + 8))
            for ($c = $startChar; $c -le $endChar; $c++) {
                $gid = [int]($startGlyph + ($c - $startChar))
                if ($gid -ne 0 -and -not $codepointToGlyph.ContainsKey([int]$c)) {
                    $codepointToGlyph[[int]$c] = $gid
                }
            }
        }
    }
}

# --- post 2.0: glyphId -> name ---
$postOff = $tables['post'].Off
if ((U32 $postOff) -ne 0x00020000) { throw 'post table is not format 2.0 - no glyph names' }
$numGlyphs = [int](U16 ($postOff + 32))
$idxBase = $postOff + 34
$nameBase = $idxBase + 2 * $numGlyphs
$customNames = [System.Collections.Generic.List[string]]::new()
$p = $nameBase
while ($p -lt $postOff + $tables['post'].Len) {
    $len = $bytes[$p]
    $customNames.Add([Text.Encoding]::ASCII.GetString($bytes, $p + 1, $len))
    $p += 1 + $len
}

$glyphToName = @{}
for ($g = 0; $g -lt $numGlyphs; $g++) {
    $idx = [int](U16 ($idxBase + 2 * $g))
    $glyphToName[$g] = if ($idx -ge 258 -and ($idx - 258) -lt $customNames.Count) { $customNames[$idx - 258] } else { "std#$idx" }
}

# --- invert to name -> codepoint(s), filter by keyword ---
$matches = foreach ($pair in $codepointToGlyph.GetEnumerator()) {
    $name = $glyphToName[$pair.Value]
    if ($null -ne $name -and $name -like "*$Keyword*") {
        [PSCustomObject]@{ Codepoint = 'U+{0:X}' -f $pair.Key; Hex = '0x{0:X}' -f $pair.Key; Name = $name }
    }
}

if (-not $matches) {
    Write-Output "No glyph names matching '$Keyword' in $([IO.Path]::GetFileName($FontPath))."
    exit 1
}

$matches | Sort-Object Name, Hex | Format-Table Name, Codepoint, Hex -AutoSize
