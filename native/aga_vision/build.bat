@echo off
setlocal
cd /d "%~dp0."

set OCVDLL=..\third_party\opencv\opencv\build\x64\vc16\bin\opencv_world4100.dll
if not exist "%OCVDLL%" (
  echo OpenCV DLL not found: %OCVDLL%
  echo Fetch and extract opencv-4.10.0-windows.exe into native\third_party\opencv first
  exit /b 1
)

set VSWHERE="%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist %VSWHERE% (
  echo vswhere.exe not found at %VSWHERE%
  exit /b 1
)

set VSDIR=
for /f "usebackq tokens=*" %%i in (`%VSWHERE% -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do (
  set VSDIR=%%i
)
if not defined VSDIR (
  echo No Visual Studio instance with the C++ toolset was found
  exit /b 1
)

set VCVARS="%VSDIR%\VC\Auxiliary\Build\vcvars64.bat"
if not exist %VCVARS% (
  echo vcvars64.bat not found at %VCVARS%
  exit /b 1
)

echo Using VS at %VSDIR%
call %VCVARS%

msbuild aga_vision.vcxproj /p:Configuration=Release /p:Platform=x64 /t:Restore;Build
if %ERRORLEVEL% NEQ 0 (
  echo Build failed, see errors above
  exit /b 1
)

echo.
echo Build OK: x64\Release\aga_vision.dll
if exist "..\..\src\Core\bin\Release\net10.0" (
  copy /Y "x64\Release\aga_vision.dll" "..\..\src\Core\bin\Release\net10.0\aga_vision.dll" >nul
  copy /Y "%OCVDLL%" "..\..\src\Core\bin\Release\net10.0\opencv_world4100.dll" >nul
  echo Copied to src\Core\bin\Release\net10.0
)
if exist "..\..\src\Core\bin\Release\net10.0\win-x64\publish" (
  copy /Y "x64\Release\aga_vision.dll" "..\..\src\Core\bin\Release\net10.0\win-x64\publish\aga_vision.dll" >nul
  copy /Y "%OCVDLL%" "..\..\src\Core\bin\Release\net10.0\win-x64\publish\opencv_world4100.dll" >nul
  echo Copied to publish dir
)
endlocal
