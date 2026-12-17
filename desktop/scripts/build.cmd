@echo off
setlocal
chcp 65001 >nul
pushd "%~dp0..\.."
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" -NoPause %*
set "build_exit=%ERRORLEVEL%"
if not "%build_exit%"=="0" (
    echo Build failed. See logs\build in the repository folder.
) else (
    echo Build completed. Press any key to close this window.
)
pause
popd
exit /b %build_exit%
