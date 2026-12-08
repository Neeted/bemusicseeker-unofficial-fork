@echo off
setlocal
if /i not "%VSCMD_ARG_TGT_ARCH%"=="x64" (
    echo Run this script in an x64 Native Tools Command Prompt for Visual Studio. 1>&2
    exit /b 1
)
if "%~2"=="" (
    echo Usage: build-x64.cmd SDK_DIR OUTPUT_DIR 1>&2
    exit /b 1
)
set "sdk=%~f1"
set "output=%~f2"
if not exist "%output%\." mkdir "%output%" || exit /b 1

pushd "%output%" || exit /b 1
cl /nologo /LD /std:c17 /utf-8 /O2 /W4 /WX /MT /Brepro /external:I "%sdk%\include" /external:W0 "%~dp0bms_video.c" /link /Brepro /MACHINE:X64 /OUT:bms_video.dll /LIBPATH:"%sdk%\bin" avformat.lib avcodec.lib avutil.lib swscale.lib
set "result=%errorlevel%"
popd
exit /b %result%
