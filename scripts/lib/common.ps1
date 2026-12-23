$ErrorActionPreference = 'Stop'

# Repository layout: source under src/, generated assets under build/ and dist/.
$RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$PythonRoot = Join-Path $RepoRoot 'src\python'
$DesktopRoot = Join-Path $RepoRoot 'src\desktop'
$BuildRoot = Join-Path $RepoRoot 'build'
$DistRoot = Join-Path $RepoRoot 'dist'
$RuntimeRoot = Join-Path $RepoRoot 'runtime'
$Solution = Join-Path $DesktopRoot 'LabelOnce.sln'

$pythonPath = if ($env:LABELONCE_PYTHON) { $env:LABELONCE_PYTHON } else { Join-Path $env:USERPROFILE 'anaconda3\envs\labelonce\python.exe' }
$dotnetPath = Join-Path $RepoRoot '.tools\dotnet\dotnet.exe'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:PYTHONUTF8 = '1'
$env:LABELONCE_SOURCE = $PythonRoot
$env:LABELONCE_PYTHON = $pythonPath
if (!(Test-Path -LiteralPath $pythonPath)) { throw '请先运行 scripts/setup.ps1 创建 labelonce 环境' }
if (!(Test-Path -LiteralPath $dotnetPath)) { throw '请先运行 scripts/setup.ps1 安装项目专用 SDK' }
