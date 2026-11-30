@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

echo.
echo   Building LocalTranslator ...
echo   ----------------------------------------

rem Publish straight into release\.
rem NOTE: keep this file ASCII-only -- cmd.exe mangles UTF-8 in batch files
rem even with chcp 65001, and a stray full-width comma gets run as a command.
set "OUT=..\release"
if not exist "%OUT%" mkdir "%OUT%"

rem release\ ships TWO files: the installer and the uninstaller.
rem
rem No LocalTranslator.exe here on purpose -- running the app without installing
rem is not a supported path (install is one double-click, there is nothing to
rem try out first), and a third identical-looking exe only makes people ask
rem which one to click.
rem
rem The uninstaller DOES ship: after installing, people lose track of where the
rem program went. Having Uninstall right next to Install means "how do I remove
rem this" is answered by the same folder they got it from.
if exist "%OUT%\LocalTranslator.exe" del /q "%OUT%\LocalTranslator.exe"

dotnet publish LocalTranslator.csproj -c Release -r win-x64 ^
  --self-contained false ^
  -p:PublishSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true ^
  -o "%OUT%"

if errorlevel 1 goto fail

rem dotnet names the output after AssemblyName. The binary picks its mode from
rem its own filename (Program.DetectMode), so these renames ARE the packaging
rem step -- no second build, no separate installer project to keep in sync.
if exist "%OUT%\Install LocalTranslator.exe" del /q "%OUT%\Install LocalTranslator.exe"
if exist "%OUT%\Uninstall LocalTranslator.exe" del /q "%OUT%\Uninstall LocalTranslator.exe"
move /y "%OUT%\LocalTranslator.exe" "%OUT%\Install LocalTranslator.exe" >nul
copy /y "%OUT%\Install LocalTranslator.exe" "%OUT%\Uninstall LocalTranslator.exe" >nul

echo.
echo   Done: %OUT%
echo     - Install LocalTranslator.exe      install (double-click this)
echo     - Uninstall LocalTranslator.exe    remove, if you no longer have
echo                                        the one in the program folder
echo.
echo   After installing, the uninstaller also sits in the program folder and
echo   in Start Menu, and the app appears in Settings ^> Apps.
echo.
echo   (requires .NET 10 Desktop Runtime)
echo.
goto end

:fail
echo.
echo   Build FAILED.
echo.
pause

:end
