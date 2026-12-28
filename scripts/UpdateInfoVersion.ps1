param(
    [Parameter(Mandatory = $true)][string]$InfoPath,
    [Parameter(Mandatory = $true)][string]$Version
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($Version)) {
    throw "Version cannot be empty."
}
if (-not (Test-Path -LiteralPath $InfoPath)) {
    throw "Info.json not found: $InfoPath"
}

$resolved = (Resolve-Path -LiteralPath $InfoPath).Path
$text = [System.IO.File]::ReadAllText($resolved, [System.Text.Encoding]::UTF8)
$pattern = '("Version"\s*:\s*")[^"]*(")'
if (-not [regex]::IsMatch($text, $pattern)) {
    throw "Version field not found in $InfoPath"
}

$updated = [regex]::Replace($text, $pattern, {
    param($match)
    return $match.Groups[1].Value + $Version + $match.Groups[2].Value
})
[System.IO.File]::WriteAllText($resolved, $updated, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "Updated $InfoPath version to $Version."
