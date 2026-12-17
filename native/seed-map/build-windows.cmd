@echo off
rem 优先使用 Visual Studio 的 64 位工具链，不可用时尝试 GCC。
rem Prefer the 64-bit Visual Studio toolchain and fall back to GCC when unavailable.
setlocal
if not exist "%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" goto gcc
for /f "usebackq delims=" %%V in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%V"
if defined VS (
    call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul
    if errorlevel 1 exit /b 1
    cl /nologo /utf-8 /LD /O2 /MT /std:c11 /D_CRT_SECURE_NO_WARNINGS "%~dp0seed_map.c" "%~dp0cubiomes\*.c" /link /OUT:cmc_seed_map.dll
    exit /b %errorlevel%
)
:gcc
where gcc >nul 2>&1
if errorlevel 1 (
    echo Install the Visual Studio C++ x64 build tools or a MinGW-w64 GCC to build the seed map.
    exit /b 1
)
gcc -std=c11 -O2 -shared -fvisibility=hidden -o cmc_seed_map.dll "%~dp0seed_map.c" "%~dp0cubiomes\*.c" -lm
exit /b %errorlevel%