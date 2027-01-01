@echo off
setlocal EnableDelayedExpansion
cd /d "%~dp0"
if "%SEAPOWER%"=="" set "SEAPOWER=G:\SteamLibrary\steamapps\common\Sea Power"
set "MANAGED=%SEAPOWER%\Sea Power_Data\Managed"
set "CORE=%SEAPOWER%\BepInEx\core"
set "OUT=%SEAPOWER%\Sea Power_Data\StreamingAssets\SeaPowerPerformanceMod"

if not exist "%MANAGED%\Seapower-Scripts.dll" (
  echo Game not found in "%SEAPOWER%"
  goto :fail
)
set "CSC="
for /d %%d in ("%ProgramFiles%\dotnet\sdk\*") do (
  if exist "%%d\Roslyn\bincore\csc.dll" set "CSC=%%d\Roslyn\bincore\csc.dll"
)
if "%CSC%"=="" (
  echo .NET SDK compiler not found. Install the .NET SDK x64.
  goto :fail
)

if not exist bin mkdir bin
> bin\build.rsp echo -nostdlib+ -target:library -optimize+ -deterministic+ -langversion:9 -nologo -nowarn:1701,1702,1607 -out:bin\SeaPowerPerformanceMod.dll
for %%f in ("%MANAGED%\*.dll") do (
  echo %%~nf| findstr /i /e ".resources" >nul || >> bin\build.rsp echo -r:"%%f"
)
>> bin\build.rsp echo -r:"%CORE%\BepInEx.dll"
>> bin\build.rsp echo -r:"%CORE%\0Harmony.dll"
>> bin\build.rsp echo PerformanceMod.cs

if exist bin\SeaPowerPerformanceMod.dll del bin\SeaPowerPerformanceMod.dll
echo Compiling...
dotnet "%CSC%" -noconfig @bin\build.rsp > build.log 2>&1
if not exist bin\SeaPowerPerformanceMod.dll (
  type build.log
  echo.
  echo BUILD FAILED. The details are in build.log
  goto :fail
)

if not exist "%OUT%" mkdir "%OUT%"
copy /y bin\SeaPowerPerformanceMod.dll "%OUT%\" >nul
if errorlevel 1 (
  echo Could not copy the mod. Close Sea Power and run this again.
  goto :fail
)
copy /y _info.ini "%OUT%\" >nul
if exist preview.jpg copy /y preview.jpg "%OUT%\" >nul
echo OK >> build.log
echo.
echo BUILD OK. Installed in "%OUT%"
pause
exit /b 0

:fail
pause
exit /b 1
