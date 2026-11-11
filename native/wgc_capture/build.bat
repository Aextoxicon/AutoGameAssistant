@echo off
setlocal
cd /d "%~dp0."

set VSWHERE="%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist %VSWHERE% (
  echo vswhere.exe not found at %VSWHERE%
  echo Install Visual Studio with the "Desktop development with C++" workload
  exit /b 1
)

set VSDIR=
for /f "usebackq tokens=*" %%i in (`%VSWHERE% -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do (
  set VSDIR=%%i
)
if not defined VSDIR (
  echo No Visual Studio instance with the C++ toolset was found
  echo Install "Desktop development with C++" from the Visual Studio Installer
  exit /b 1
)

set VCVARS="%VSDIR%\VC\Auxiliary\Build\vcvars64.bat"
if not exist %VCVARS% (
  echo vcvars64.bat not found at %VCVARS%
  exit /b 1
)

echo Using VS at %VSDIR%
call %VCVARS%

msbuild wgc_capture.vcxproj /p:Configuration=Release /p:Platform=x64 /t:Restore;Build
if %ERRORLEVEL%==0 (
  echo.
  echo Build OK: x64\Release\wgc_capture.dll
  if exist "..\..\src\Core\bin\Release\net10.0" (
    copy /Y "x64\Release\wgc_capture.dll" "..\..\src\Core\bin\Release\net10.0\wgc_capture.dll" >nul
    echo Copied to ..\..\src\Core\bin\Release\net10.0\wgc_capture.dll (for dotnet run --capture)
  ) else (
    echo Target dir ..\..\src\Core\bin\Release\net10.0 not found
    echo Run "dotnet build -c Release" first, or copy the DLL next to aga.exe manually
  )
) else (
  echo Build failed, see errors above
)
endlocal
