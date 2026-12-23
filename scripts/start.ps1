param([string]$Project)
. (Join-Path $PSScriptRoot 'lib\common.ps1')
Push-Location $DesktopRoot
try {
    & $dotnetPath build LabelOnce.sln -c Release --nologo
    if ($LASTEXITCODE) { throw 'WPF 编译失败' }
    $exe=Join-Path $DesktopRoot 'LabelOnce.Desktop\bin\Release\net10.0-windows\win-x64\LabelOnce.exe'
    if ($Project) { & $exe $Project } else { & $exe }
} finally { Pop-Location }
