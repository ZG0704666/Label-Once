param(
    [switch]$SkipBackend,
    [switch]$IncludeAiRuntime,
    [switch]$NoPause,
    [string]$Version,
    [string]$ModelScopeRepo,
    [long]$MaxPackageBytes = 5000000000
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding
. (Join-Path $PSScriptRoot 'lib\common.ps1')

$releaseRoot = Join-Path $DistRoot 'TrainStudio-WPF'
$buildId = Get-Date -Format 'yyyyMMdd-HHmmss'
$stageRoot = Join-Path $BuildRoot 'wpf-stage'
$logRoot = Join-Path $BuildRoot 'logs'
$logPath = Join-Path $logRoot "build-$buildId.log"
New-Item -ItemType Directory -Force -Path $logRoot, $stageRoot | Out-Null
if (Test-Path -LiteralPath $stageRoot) { Get-ChildItem -LiteralPath $stageRoot -Force | Remove-Item -Recurse -Force }
Start-Transcript -LiteralPath $logPath -Force | Out-Null

function Invoke-BuildStep([string]$Name, [scriptblock]$Action) {
    Write-Host "[$(Get-Date -Format o)] START $Name"
    $global:LASTEXITCODE = 0
    & $Action
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE" }
    Write-Host "[$(Get-Date -Format o)] PASS $Name"
}

try {
    Write-Host "Build log: $logPath"
    Write-Host "PowerShell: $($PSVersionTable.PSVersion)"
    Write-Host "Python: $pythonPath"
    Write-Host "dotnet: $dotnetPath"
    Write-Host "Profile: $(if ($IncludeAiRuntime) { 'AI component assets' } else { 'lightweight main package' })"
    if ($IncludeAiRuntime -and !$Version) { throw '-IncludeAiRuntime requires -Version vX.Y.Z matching the GitHub Release tag' }
    Invoke-BuildStep 'environment-check' {
        if (!(Test-Path -LiteralPath $pythonPath)) { throw 'Python environment not found; run scripts/setup.ps1 first' }
        if (!(Test-Path -LiteralPath $dotnetPath)) { throw '.NET SDK not found; run scripts/setup.ps1 first' }
        & $dotnetPath --version
        & $pythonPath --version
    }

    Push-Location $RepoRoot
    try {
        $backendFolder = if ($IncludeAiRuntime) { 'backend-ai' } else { 'backend' }
        $backendSource = Join-Path $BuildRoot $backendFolder
        if (!$SkipBackend) {
            $env:LABELONCE_BUILD_PROFILE = if ($IncludeAiRuntime) { 'full' } else { 'lightweight' }
            try {
                Invoke-BuildStep 'pyinstaller-backend' {
                    & $pythonPath -m PyInstaller --noconfirm --clean `
                        --workpath (Join-Path $BuildRoot 'pyinstaller') `
                        --distpath $BuildRoot `
                        (Join-Path $RepoRoot 'packaging\pyinstaller\Backend.spec')
                }
            }
            finally { Remove-Item Env:\LABELONCE_BUILD_PROFILE -ErrorAction SilentlyContinue }
        } elseif (!(Test-Path -LiteralPath (Join-Path $backendSource 'backend.exe'))) {
            throw "-SkipBackend requires an existing $backendSource/backend.exe"
        }
        $expectedProfile = if ($IncludeAiRuntime) { 'full' } else { 'lightweight' }
        $profileFile = Join-Path $backendSource 'build-profile.txt'
        if (!(Test-Path -LiteralPath $profileFile) -or (Get-Content -LiteralPath $profileFile -Raw).Trim() -ne $expectedProfile) {
            throw 'Backend profile does not match; rebuild without -SkipBackend'
        }

        if ($IncludeAiRuntime) {
            Invoke-BuildStep 'package-ai-components' {
                $packageArgs = @('--runtime', $backendSource, '--output', (Join-Path $DistRoot 'ai-components'), '--version', $Version)
                $effectiveModelScopeRepo = if ($ModelScopeRepo) { $ModelScopeRepo } elseif ($env:LABELONCE_MODELSCOPE_REPO) { $env:LABELONCE_MODELSCOPE_REPO } else { 'ZG0704666/label-once-ai-runtime' }
                if ($effectiveModelScopeRepo) { $packageArgs += @('--modelscope-repo', $effectiveModelScopeRepo) }
                & $pythonPath (Join-Path $RepoRoot 'scripts\package_ai_components.py') @packageArgs
            }
            Write-Host "Optional AI assets: $(Join-Path $DistRoot 'ai-components')"
            return
        }

        Invoke-BuildStep 'wpf-publish' {
            & $dotnetPath publish (Join-Path $DesktopRoot 'LabelOnce.Desktop\LabelOnce.Desktop.csproj') -c Release -r win-x64 --self-contained true -p:RestoreLockedMode=true -p:PublishSingleFile=false -o $stageRoot
        }
        $backendTarget = Join-Path $stageRoot 'backend'
        New-Item -ItemType Directory -Force $backendTarget | Out-Null
        Copy-Item -Path (Join-Path $backendSource '*') -Destination $backendTarget -Recurse -Force

        foreach ($relativePath in @('src\desktop\README.md', 'requirements.lock.txt', 'docs\WPF_ACCEPTANCE.md', 'docs\PROGRESSIVE_WORKFLOWS.md', 'docs\ANNOTATION_TO_TRAINING.md')) {
            $file = Join-Path $RepoRoot $relativePath
            if (Test-Path -LiteralPath $file) { Copy-Item -LiteralPath $file -Destination $stageRoot -Force }
        }
        $branding = Join-Path $RepoRoot 'assets\branding'
        if (Test-Path -LiteralPath $branding) {
            $brandingTarget = Join-Path $stageRoot 'assets\branding'
            New-Item -ItemType Directory -Force $brandingTarget | Out-Null
            Copy-Item -Path (Join-Path $branding '*') -Destination $brandingTarget -Recurse -Force
        }

        $inventory = @(Get-ChildItem -LiteralPath $stageRoot -File -Recurse | ForEach-Object {
            [pscustomobject]@{ path = $_.FullName.Substring($stageRoot.Length + 1); bytes = $_.Length }
        })
        $inventory | Sort-Object bytes -Descending | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $stageRoot 'package-inventory.json') -Encoding utf8
        $bytes = [long]((Get-ChildItem -LiteralPath $stageRoot -File -Recurse | Measure-Object -Property Length -Sum).Sum)
        Write-Host "[$(Get-Date -Format o)] PACKAGE_BYTES $bytes"
        if ($MaxPackageBytes -gt 0 -and $bytes -gt $MaxPackageBytes) { throw "Package size $bytes exceeds limit $MaxPackageBytes bytes" }

        $releaseParent = Split-Path -Parent $releaseRoot
        New-Item -ItemType Directory -Force $releaseParent | Out-Null
        $backupRoot = "$releaseRoot.previous-$buildId"
        if (Test-Path -LiteralPath $releaseRoot) { Move-Item -LiteralPath $releaseRoot -Destination $backupRoot }
        try { Move-Item -LiteralPath $stageRoot -Destination $releaseRoot }
        catch {
            if (Test-Path -LiteralPath $backupRoot) { Move-Item -LiteralPath $backupRoot -Destination $releaseRoot }
            throw
        }
        if (Test-Path -LiteralPath $backupRoot) { Remove-Item -LiteralPath $backupRoot -Recurse -Force }
    } finally { Pop-Location }
    Write-Host "Package: $(Join-Path $releaseRoot 'LabelOnce.exe')"
    Write-Host "Package bytes: $bytes"
} catch {
    Write-Host "[$(Get-Date -Format o)] BUILD_FAILED $($_.Exception.Message)"
    Write-Host "Build log: $logPath"
    throw
} finally {
    Stop-Transcript | Out-Null
    if (!$NoPause -and ![Console]::IsInputRedirected) {
        [void](Read-Host '构建结束，按 Enter 关闭窗口')
    }
}
