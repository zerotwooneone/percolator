<#
.SYNOPSIS
  Mechanical pre-audit for net-diff code reviews (0 AI tokens).
.DESCRIPTION
  Runs git diff stats, high-churn file detection, and regex scans on added lines
  between -Base and -Head, outputting Markdown tables ready for a review plan.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Base,

    [string]$Head = "HEAD",

    [int]$ChurnThreshold = 4
)

$ErrorActionPreference = "Stop"

$range = "$Base..$Head"
$shortstat = git diff --shortstat $range
$commitCount = (git rev-list --count $range).Trim()

Write-Output "## Mechanical Pre-Audit ($range)"
Write-Output ""
Write-Output "- **Commits:** $commitCount"
Write-Output "- **Net diff:** $($shortstat.Trim())"
Write-Output ""

# 1. High-churn files (existing at HEAD)
Write-Output "### High-churn files (touched by >= $ChurnThreshold commits, present at HEAD)"
Write-Output ""
$churnCounts = @{}
git log --format="" --name-only $range | Where-Object { $_ -and $_.Trim() -ne "" } | ForEach-Object {
    $p = $_.Trim()
    if ($churnCounts.ContainsKey($p)) { $churnCounts[$p]++ } else { $churnCounts[$p] = 1 }
}

$highChurn = $churnCounts.GetEnumerator() |
    Where-Object { $_.Value -ge $ChurnThreshold -and (Test-Path $_.Key) } |
    Sort-Object Value -Descending

if ($highChurn) {
    foreach ($entry in $highChurn) {
        Write-Output "- ``$($entry.Key)`` ($($entry.Value))"
    }
} else {
    Write-Output "- _none_"
}
Write-Output ""

# 2. Scan added lines in net diff
$patterns = [ordered]@{
    "Magic sleeps / timing (Task.Delay, Thread.Sleep)" = '\b(Task\.Delay|Thread\.Sleep)\s*\('
    "Service-locator / IServiceProvider"               = '\b(IServiceProvider|GetRequiredService|GetService)\b'
    "Bare catch blocks"                                = '\bcatch\s*(\([^)]*\))?\s*\{\s*\}'
    "Unbounded MemoryStream"                           = '\bnew\s+MemoryStream\s*\(\s*\)'
    "Unyielding while(true) loops"                     = '\bwhile\s*\(\s*true\s*\)'
    "Pragmas / TODOs / in-code QMS tags"               = '(#pragma\s+warning\s+disable|\b(TODO|HACK|FIXME)\b|Implements\s+DEP-|//\s*Req:)'
}

$hits = @{}
foreach ($k in $patterns.Keys) { $hits[$k] = [System.Collections.Generic.List[string]]::new() }

$currentFile = ""
$currentLine = 0

git diff -U0 $range -- '*.cs' '*.axaml' '*.yml' '*.yaml' | ForEach-Object {
    $line = $_
    if ($line -match '^\+\+\+ b/(.+)$') {
        $currentFile = $Matches[1]
    } elseif ($line -match '^@@ -\d+(?:,\d+)? \+(\d+)(?:,\d+)? @@') {
        $currentLine = [int]$Matches[1]
    } elseif ($line.StartsWith('+') -and -not $line.StartsWith('+++')) {
        $code = $line.Substring(1)
        if ($currentFile -notmatch '\.Designer\.cs$') {
            foreach ($k in $patterns.Keys) {
                if ($code -match $patterns[$k]) {
                    $snippet = $code.Trim()
                    if ($snippet.Length -gt 90) { $snippet = $snippet.Substring(0, 90) + "..." }
                    $hits[$k].Add("| ``${currentFile}:${currentLine}`` | ``$($snippet -replace '\|', '\|')`` |")
                }
            }
        }
        $currentLine++
    }
}

foreach ($k in $patterns.Keys) {
    Write-Output "### $k"
    Write-Output ""
    if ($hits[$k].Count -eq 0) {
        Write-Output "- _zero hits_"
    } else {
        Write-Output "| Location @ HEAD | Added line |"
        Write-Output "|---|---|"
        foreach ($row in $hits[$k]) { Write-Output $row }
    }
    Write-Output ""
}
