@echo off
setlocal
pushd "%~dp0"

echo ============================================================================
echo Publishing Mute Engine Studio (Release, win-x64, Self-Contained)
echo ============================================================================

dotnet publish "src\MuteEngine.Studio\MuteEngine.Studio.csproj" -c Release -r win-x64 --self-contained true -o "publish\MuteEngineStudio-win-x64"

if %ERRORLEVEL% NEQ 0 (
    echo.
    echo [ERROR] Publish failed with exit code %ERRORLEVEL%.
    popd
    exit /b %ERRORLEVEL%
)

echo.
echo [SUCCESS] Build published to: %~dp0publish\MuteEngineStudio-win-x64
popd
endlocal
