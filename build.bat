@echo off
cd /d "%~dp0"
set "DOTNET=dotnet"
where dotnet >nul 2>nul
if errorlevel 1 (
  if exist "%ProgramFiles%\dotnet\dotnet.exe" (
    set "DOTNET=%ProgramFiles%\dotnet\dotnet.exe"
  ) else (
    echo [ERROR] .NET SDK not found. Please do step 1 in README.md.
    pause
    exit /b 1
  )
)
echo Building FloatRec...
"%DOTNET%" publish FloatRec.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
if errorlevel 1 (
  echo.
  echo [ERROR] Build failed. Copy the messages above and ask Claude.
  pause
  exit /b 1
)
echo.
echo Done!  publish\FloatRec.exe
explorer publish
pause
