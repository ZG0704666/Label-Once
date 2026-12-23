param([string]$ModelSource)
$ErrorActionPreference='Stop'
$RepoRoot = Split-Path $PSScriptRoot -Parent
if (!$ModelSource) { $ModelSource = Join-Path $RepoRoot 'dist\TrainStudio-WPF' }
foreach ($folder in @('models','sam')) {
    $weightSource = Join-Path $ModelSource $folder
    if (!(Test-Path -LiteralPath $weightSource)) { throw "Missing model directory: $weightSource" }
    $weightTarget = Join-Path $RepoRoot "runtime\weights\$folder"
    New-Item -ItemType Directory -Force -Path $weightTarget | Out-Null
    Get-ChildItem -LiteralPath $weightSource -Filter '*.pt' -File | Copy-Item -Destination $weightTarget
}
Write-Host 'External weights ready under runtime/weights; excluded by .gitignore.'
