. (Join-Path $PSScriptRoot 'lib\common.ps1')
Push-Location $RepoRoot
try {
    & $pythonPath -m pytest -q
    if ($LASTEXITCODE) { throw 'Python 测试失败' }
    Push-Location $DesktopRoot
    try {
        & $dotnetPath run --project LabelOnce.Core.Tests -c Release
        if ($LASTEXITCODE) { throw '几何测试失败' }
    } finally { Pop-Location }
} finally { Pop-Location }
