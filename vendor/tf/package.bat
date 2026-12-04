@echo off

setlocal EnableExtensions

pushd "%~dp0"



call build.bat release || goto :fail

call tests\run_all_tests.bat quick "%CD%\out\build\windows-ninja-release" || goto :fail

where cpack >nul 2>nul || (echo [package] CPack was not found on PATH. Install a complete CMake distribution. & goto :fail)

where python >nul 2>nul || (echo [package] Python 3 is required for the source archive. & goto :fail)



set "BUILD_DIR=out\build\windows-ninja-release"

set "PACKAGES_DIR=out\packages"

if not exist "%PACKAGES_DIR%" mkdir "%PACKAGES_DIR%"



cpack --config "%BUILD_DIR%\CPackConfig.cmake" -B "%PACKAGES_DIR%" || goto :fail

python scripts\package_source.py || goto :fail



echo [package] generated packages in %~dp0%PACKAGES_DIR%

popd

endlocal

exit /b 0



:fail

popd

endlocal

exit /b 1

