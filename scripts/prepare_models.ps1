param(
    [string]$ModelSource,
    [switch]$Force
)
$ErrorActionPreference='Stop'
$RepoRoot = Split-Path $PSScriptRoot -Parent
$WeightTarget = Join-Path $RepoRoot 'runtime\weights'

function Copy-Weights([string]$source) {
    $copied = 0
    foreach ($folder in @('models','sam')) {
        $weightSource = Join-Path $source $folder
        if (!(Test-Path -LiteralPath $weightSource)) { continue }
        $target = Join-Path $WeightTarget $folder
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        foreach ($file in Get-ChildItem -LiteralPath $weightSource -Filter '*.pt' -File) {
            $destination = Join-Path $target $file.Name
            if ((Test-Path -LiteralPath $destination) -and !$Force) { Write-Host "Skip existing $folder\$($file.Name)"; continue }
            Copy-Item -LiteralPath $file.FullName -Destination $destination -Force
            $copied++
        }
    }
    return $copied
}

# Default sources, in order: the AI component the app installed, then the packaged weights zip.
if (!$ModelSource) {
    $componentsRoot = Join-Path $env:LOCALAPPDATA 'LabelOnce\components'
    $pointer = Join-Path $componentsRoot 'active.json'
    if (Test-Path -LiteralPath $pointer) {
        $active = (Get-Content -LiteralPath $pointer -Raw | ConvertFrom-Json).Trim()
        $installed = Join-Path $componentsRoot $active
        if (Test-Path -LiteralPath (Join-Path $installed 'models')) { $ModelSource = $installed }
    }
}
if (!$ModelSource) {
    $zip = Join-Path $RepoRoot 'dist\ai-components\ai-weights.zip'
    if (Test-Path -LiteralPath $zip) { $ModelSource = $zip }
}
if (!$ModelSource) {
    throw '未找到权重来源。请先安装 AI 组件，或用 -ModelSource 指向包含 models\ 与 sam\ 的目录、ai-weights.zip 或已安装的组件目录。'
}

if ((Test-Path -LiteralPath $ModelSource) -and (Get-Item -LiteralPath $ModelSource).PSIsContainer -eq $false) {
    $staging = Join-Path $RepoRoot 'build\weights-staging'
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $staging | Out-Null
    Expand-Archive -LiteralPath $ModelSource -DestinationPath $staging -Force
    $copied = Copy-Weights $staging
} else {
    $copied = Copy-Weights $ModelSource
}
if ($copied -eq 0) { throw "没有复制任何权重：$ModelSource 下未找到 models\*.pt 或 sam\*.pt（轻量主包 dist\TrainStudio-WPF 不含权重）" }
Write-Host "Copied $copied weight file(s) into runtime\weights from $ModelSource; excluded by .gitignore."
