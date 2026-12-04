@echo off
setlocal EnableExtensions
set "MODE=%~1"
if "%MODE%"=="" set "MODE=quick"
if /I not "%MODE%"=="quick" if /I not "%MODE%"=="full" (
  echo Usage: tests\run_all_tests.bat [quick^|full] [build-directory]
  exit /b 2
)
pushd "%~dp0.."
set "BUILD_DIR=%~2"
if "%BUILD_DIR%"=="" set "BUILD_DIR=%CD%\out\build\windows-ninja-release"
if not exist "%BUILD_DIR%\CTestTestfile.cmake" (
  echo [test] CTest build directory not found: %BUILD_DIR%
  echo [test] Configure and build first, or pass the build directory as the second argument.
  popd
  exit /b 2
)
where ctest >nul 2>nul || (echo [test] CTest was not found on PATH. Install CMake. & popd & exit /b 2)
if /I "%MODE%"=="full" (
  echo [test] Running quick and full CTest profiles...
  ctest --test-dir "%BUILD_DIR%" --output-on-failure -L "quick|full"
) else (
  echo [test] Running quick CTest profile...
  ctest --test-dir "%BUILD_DIR%" --output-on-failure -L quick
)
set "RC=%ERRORLEVEL%"
echo.
if not "%RC%"=="0" echo [test] FAILED with exit code %RC%.
if "%RC%"=="0" echo [test] ALL SELECTED TESTS PASSED.
popd
exit /b %RC%
