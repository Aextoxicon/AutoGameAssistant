@echo off
setlocal
cd /d "%~dp0"

set "PROJ=src\Core\Core.csproj"
set "PUBDIR=src\Core\bin\Release\net10.0\win-x64\publish"
set "DIST=dist"
set "NATIVE=native\wgc_capture\x64\Release\wgc_capture.dll"
set "VERSION=%~1"
if not defined VERSION (
  for /f %%i in ('powershell.exe -NoProfile -Command "(Get-Date).ToString('yyMMdd')"') do set "VERSION=%%i"
)
echo %VERSION%| findstr /r "^[0-9][0-9][0-9][0-9][0-9][0-9]$" >nul
if errorlevel 1 (
  echo [ERROR] VERSION must be YYMMDD, for example 261130
  exit /b 1
)

echo === AOT publish + dist packaging - aga %VERSION% ===
echo.

where dotnet >nul 2>&1
if errorlevel 1 (
  echo [ERROR] dotnet not found in PATH
  exit /b 1
)

if not exist "%NATIVE%" (
  echo [WARN] Native DLL not built yet:
  echo         %NATIVE%
  echo         Run native\wgc_capture\build.bat if capture/OCR is needed
  echo.
)

echo [1/3] Publishing AOT binary...
dotnet publish "%PROJ%" -c Release -r win-x64 --nologo -p:AgaVersion=%VERSION%
if errorlevel 1 (
  echo [ERROR] dotnet publish failed
  exit /b 1
)

echo.
echo [2/3] Verifying publish output...
if not exist "%PUBDIR%\aga.exe" (
  echo [ERROR] %PUBDIR%\aga.exe not found
  exit /b 1
)

echo.
echo [3/3] Assembling %DIST%...
if not exist "%DIST%" mkdir "%DIST%"

rem 增量覆盖不删目标，用户手动放的gguf不会被清掉
robocopy "%PUBDIR%" "%DIST%" aga.exe wgc_capture.dll /NFL /NDL /NJH /NJS /NC /NS
if errorlevel 8 (
  echo [ERROR] copy binaries failed
  exit /b 1
)

rem 交付包只带template.json，game.*.json示例不进dist
robocopy "config" "%DIST%\config" template.json /NFL /NDL /NJH /NJS /NC /NS
if errorlevel 8 (
  echo [ERROR] copy template failed
  exit /b 1
)

robocopy "models" "%DIST%\models" *.gbnf /NFL /NDL /NJH /NJS /NC /NS
if errorlevel 8 (
  echo [ERROR] copy grammar failed
  exit /b 1
)
> "%DIST%\version.txt" echo %VERSION%

echo.
echo === OK ===
echo   publish: %CD%\%PUBDIR%
echo   dist:    %CD%\%DIST%
echo.
echo dist contents:
dir /b "%DIST%"
echo.
echo NOTE: gguf not copied. Put it in manually:
echo   %CD%\%DIST%\models\
echo Otherwise --nominate fails with model file not found.
endlocal
