param(
    [Parameter(Mandatory = $true)][string]$Path,
    [Parameter(Mandatory = $true)][string]$Id,
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$DownloadUrl = ""
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($Version)) {
    throw "Version cannot be empty."
}

$content = @"
{
  "Releases": [
    {
      "Id": "$Id",
      "Version": "$Version",
      "DownloadUrl": "$DownloadUrl"
    }
  ]
}
"@
$content = $content.Replace("`r`n", "`n")

if (Test-Path -LiteralPath $Path) {
    $existing = [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
    if ($existing.Replace("`r`n", "`n") -eq $content) {
        exit 0
    }
}

[System.IO.File]::WriteAllText($Path, $content, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "Updated $Path version to $Version."
