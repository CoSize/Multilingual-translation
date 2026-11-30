@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

echo.
echo   Building LocalTranslator (standalone, no runtime needed) ...
echo   ----------------------------------------

rem Self-contained build: bundles the .NET runtime so it runs on a PC without
rem the Desktop Runtime installed. Bigger (~70 MB), so it lives in its own
rem folder and is not what release\ ships by default.
set "OUT=..\release-standalone"
if not exist "%OUT%" mkdir "%OUT%"

dotnet publish LocalTranslator.csproj -c Release -r win-x64 ^
  --self-contained true ^
  -p:PublishSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true ^
  -o "%OUT%"

if errorlevel 1 goto fail

echo.
echo   Done: %OUT%\LocalTranslator.exe
echo   (self-contained - can be copied to any Windows 10/11 x64 PC)
echo.
goto end

:fail
echo.
echo   Build FAILED.
echo.
pause

:end
