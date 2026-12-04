@echo off
setlocal EnableExtensions
pushd "%~dp0"

set "CONFIG=release"
if /I "%~1"=="debug" set "CONFIG=debug"
if not "%~1"=="" if /I not "%~1"=="debug" if /I not "%~1"=="release" (
  echo Usage: build.bat [release^|debug]
  goto :fail
)

where cmake >nul 2>nul || (echo [build] CMake 3.21+ was not found on PATH. & goto :fail)
where ninja >nul 2>nul || (echo [build] Ninja was not found on PATH. Install Ninja or use your IDE's bundled Ninja. & goto :fail)

set "PRESET=windows-ninja-release"
if /I "%CONFIG%"=="debug" set "PRESET=windows-ninja-debug"

rem Prefer a compiler already configured by CLion, VS Code, or the current shell.
where cl >nul 2>nul
if not errorlevel 1 goto :compiler_ready
where g++ >nul 2>nul
if not errorlevel 1 goto :compiler_ready

rem Optional convenience: initialize Visual C++ Build Tools if installed; the full IDE is not required.
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" set "VSWHERE=%ProgramFiles%\Microsoft Visual Studio\Installer\vswhere.exe"
set "VSPATH="
if exist "%VSWHERE%" (
  for /f "usebackq tokens=*" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSPATH=%%i"
)
if defined VSPATH (
  if exist "%VSPATH%\VC\Auxiliary\Build\vcvars64.bat" (
    call "%VSPATH%\VC\Auxiliary\Build\vcvars64.bat" >nul
    if errorlevel 1 goto :fail
    where cl >nul 2>nul
    if not errorlevel 1 goto :compiler_ready
  )
)

echo [build] No Windows C++ compiler found.
echo [build] Install Microsoft C++ Build Tools, add MinGW-w64 to PATH, or configure a compiler in CLion.
goto :fail

:compiler_ready
cmake --preset %PRESET% || goto :fail
cmake --build --preset %PRESET% --parallel || goto :fail

echo [build] success: out\build\%PRESET%\tf.exe
popd
endlocal
exit /b 0

:fail
popd
endlocal
exit /b 1
