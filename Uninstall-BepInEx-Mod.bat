@echo off
setlocal
title Easy Red 2 - BepInEx ^& Mod Manager (Disable / Restore / Uninstall)

set "SCRIPT_DIR=%~dp0"
set "BH_BAT_FILE=%~f0"
setlocal EnableDelayedExpansion
if "!SCRIPT_DIR:~-1!"=="\" set "SCRIPT_DIR=!SCRIPT_DIR:~0,-1!"
set "GAME_DIR="

if exist "!SCRIPT_DIR!\Easy Red 2.exe" (
    set "GAME_DIR=!SCRIPT_DIR!"
    goto :FOUND_GAME
)

for /f "usebackq delims=" %%D in (`powershell -NoProfile -ExecutionPolicy Bypass -Command "$c=[IO.File]::ReadAllText($env:BH_BAT_FILE,[Text.Encoding]::UTF8); $m='#'+'__PS_RESOLVE__'; $i=$c.IndexOf($m); if($i -ge 0){&([scriptblock]::Create($c.Substring($i)))}"`) do (
    if not defined GAME_DIR set "GAME_DIR=%%D"
)

if not defined GAME_DIR goto :ASK_MANUAL_DIR
if not exist "!GAME_DIR!\Easy Red 2.exe" goto :ASK_MANUAL_DIR

:FOUND_GAME
cd /d "!GAME_DIR!"

tasklist /FI "IMAGENAME eq Easy Red 2.exe" 2>NUL | find /I "Easy Red 2.exe" >NUL
if "%ERRORLEVEL%"=="0" goto :GAME_RUNNING

:MENU
cls
echo ============================================================================
echo   Easy Red 2 - BepInEx ^& Humanized AI Mod Manager
echo   Game Folder: !GAME_DIR!
echo ============================================================================
if exist "winhttp.dll" (
    echo   Current Status: [MODDED - BepInEx Active]
) else if exist "_BepInEx_Disabled_Backup\winhttp.dll" (
    echo   Current Status: [VANILLA - BepInEx Temporarily Disabled ^& Backed Up]
) else (
    echo   Current Status: [VANILLA - BepInEx Not Installed]
)
echo ============================================================================
echo.
echo   [1] Play Vanilla Temporarily (Backup ^& Disable BepInEx + Mods)
echo   [2] Restore Modded Game      (Re-enable Backed-Up BepInEx + Mods)
echo   [3] Uninstall Completely     (Permanently Remove BepInEx + Mods)
echo   [4] Exit
echo.
set "CHOICE="
set /p CHOICE="Select an option [1-4]: "

if "!CHOICE!"=="1" goto :DISABLE_MODS
if "!CHOICE!"=="2" goto :RESTORE_MODS
if "!CHOICE!"=="3" goto :UNINSTALL_MODS
if "!CHOICE!"=="4" exit /b 0
goto :MENU

:DISABLE_MODS
echo.
if exist "_BepInEx_Disabled_Backup\winhttp.dll" (
    echo [ERROR] A previous backup already exists in _BepInEx_Disabled_Backup\.
    echo         Restore it with [2] or uninstall with [3] before disabling again.
    echo.
    pause
    goto :MENU
)
if not exist "winhttp.dll" if not exist "BepInEx" (
    echo [INFO] BepInEx is already disabled or not installed.
    echo.
    pause
    goto :MENU
)
if not exist "_BepInEx_Disabled_Backup" mkdir "_BepInEx_Disabled_Backup"
set "MOVE_ERR=0"
for %%I in ("BepInEx" "dotnet" "winhttp.dll" "doorstop_config.ini" ".doorstop_version" "changelog.txt") do (
    if exist "%%~I" (
        if exist "_BepInEx_Disabled_Backup\%%~I" (
            echo   [ERROR] Backup already contains %%~I - skipped to avoid overwrite.
            set "MOVE_ERR=1"
        ) else (
            move /Y "%%~I" "_BepInEx_Disabled_Backup\" >NUL
            if errorlevel 1 (
                echo   [ERROR] Failed to move %%~I to _BepInEx_Disabled_Backup\.
                set "MOVE_ERR=1"
            ) else (
                echo   Moved %%~I -^> _BepInEx_Disabled_Backup\
            )
        )
    )
)
if not "!MOVE_ERR!"=="0" (
    echo.
    echo [WARNING] Some items could not be moved. Check open files or permissions and try again.
    echo.
    pause
    exit /b 1
)
echo.
echo [SUCCESS] Easy Red 2 is now 100%% Vanilla!
echo           Run this file again and choose [2] whenever you want to restore your mods.
echo.
pause
exit /b 0

:RESTORE_MODS
echo.
if not exist "_BepInEx_Disabled_Backup" (
    echo [INFO] No backup folder ^(_BepInEx_Disabled_Backup^) found to restore.
    echo.
    pause
    goto :MENU
)
set "MOVE_ERR=0"
for %%I in ("BepInEx" "dotnet" "winhttp.dll" "doorstop_config.ini" ".doorstop_version" "changelog.txt") do (
    if exist "_BepInEx_Disabled_Backup\%%~I" (
        if exist "%%~I" (
            echo   [ERROR] %%~I already exists in game folder - skipped to avoid overwrite.
            set "MOVE_ERR=1"
        ) else (
            move /Y "_BepInEx_Disabled_Backup\%%~I" "." >NUL
            if errorlevel 1 (
                echo   [ERROR] Failed to restore %%~I.
                set "MOVE_ERR=1"
            ) else (
                echo   Restored %%~I
            )
        )
    )
)
if not "!MOVE_ERR!"=="0" (
    echo.
    echo [WARNING] Some items could not be restored. Backup folder was kept intact.
    echo.
    pause
    exit /b 1
)
rd "_BepInEx_Disabled_Backup" 2>NUL
echo.
echo [SUCCESS] BepInEx and all your mods/configs have been restored!
echo.
pause
exit /b 0

:UNINSTALL_MODS
echo.
set "CONFIRM="
set /p CONFIRM="Are you sure you want to permanently delete BepInEx and all plugins? (Y/N): "
if /I not "!CONFIRM!"=="Y" goto :MENU
if exist "BepInEx" rd /s /q "BepInEx"
if exist "dotnet" rd /s /q "dotnet"
if exist "_BepInEx_Disabled_Backup" rd /s /q "_BepInEx_Disabled_Backup"
for %%F in ("winhttp.dll" "doorstop_config.ini" ".doorstop_version" "changelog.txt") do (
    if exist "%%~F" del /f /q "%%~F"
)
echo.
echo [SUCCESS] BepInEx and all mods have been completely uninstalled.
echo.
pause
exit /b 0

:ASK_MANUAL_DIR
echo [!] Could not auto-detect your Easy Red 2 folder.
set "MANUAL_DIR="
set /p MANUAL_DIR="Paste your Easy Red 2 folder path (where Easy Red 2.exe is) or press Enter to exit: "
if not defined MANUAL_DIR goto :NOT_FOUND
set "MANUAL_DIR=!MANUAL_DIR:"=!"
if "!MANUAL_DIR!"=="" goto :NOT_FOUND
if "!MANUAL_DIR:~-1!"=="\" set "MANUAL_DIR=!MANUAL_DIR:~0,-1!"
if exist "!MANUAL_DIR!\Easy Red 2.exe" (
    set "GAME_DIR=!MANUAL_DIR!"
    goto :FOUND_GAME
)
goto :NOT_FOUND

:NOT_FOUND
echo ============================================================================
echo [ERROR] "Easy Red 2.exe" could not be located automatically.
echo         Started from: !SCRIPT_DIR!
echo.
echo Please place this script inside your Easy Red 2 game folder
echo e.g. Steam\steamapps\common\Easy Red 2
echo ============================================================================
echo.
pause
exit /b 1

:GAME_RUNNING
echo ============================================================================
echo [ERROR] Easy Red 2 is currently running!
echo Please close Easy Red 2 before modifying or uninstalling BepInEx files.
echo ============================================================================
echo.
pause
exit /b 1

#__PS_RESOLVE__
$candidates = [System.Collections.Generic.List[string]]::new()
$sd = $env:SCRIPT_DIR
if (-not [string]::IsNullOrWhiteSpace($sd)) {
    $t = $sd.TrimEnd('\')
    $candidates.Add($t)
    $p1 = Split-Path $t -Parent
    if ($p1) {
        $candidates.Add($p1)
        $p2 = Split-Path $p1 -Parent
        if ($p2) { $candidates.Add($p2) }
    }
}
if (-not [string]::IsNullOrWhiteSpace($env:EASY_RED_2_DIR)) {
    $candidates.Add($env:EASY_RED_2_DIR.TrimEnd('\'))
}
$steamPaths = @()
foreach ($reg in @(
    @{ Path = 'HKCU:\Software\Valve\Steam'; Name = 'SteamPath' },
    @{ Path = 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam'; Name = 'InstallPath' },
    @{ Path = 'HKLM:\SOFTWARE\Valve\Steam'; Name = 'InstallPath' }
)) {
    try {
        $prop = Get-ItemProperty -Path $reg.Path -Name $reg.Name -ErrorAction SilentlyContinue
        $val = if ($prop) { $prop.($reg.Name) } else { $null }
        if (-not [string]::IsNullOrWhiteSpace($val)) {
            $steamPaths += ($val -replace '/', '\')
        }
    } catch {}
}
foreach ($sp in ($steamPaths | Select-Object -Unique)) {
    $candidates.Add((Join-Path $sp 'steamapps\common\Easy Red 2'))
    $vdf = Join-Path $sp 'steamapps\libraryfolders.vdf'
    if (Test-Path $vdf) {
        try {
            $vdfText = Get-Content $vdf -Raw -ErrorAction SilentlyContinue
            foreach ($m in [regex]::Matches($vdfText, '"path"\s+"([^"]+)"')) {
                $lib = $m.Groups[1].Value -replace '\\\\', '\'
                $candidates.Add((Join-Path $lib 'steamapps\common\Easy Red 2'))
            }
        } catch {}
    }
}
foreach ($drive in (Get-PSDrive -PSProvider FileSystem -ErrorAction SilentlyContinue)) {
    $root = $drive.Root
    $candidates.Add((Join-Path $root 'SteamLibrary\steamapps\common\Easy Red 2'))
    $candidates.Add((Join-Path $root 'Steam\steamapps\common\Easy Red 2'))
    $candidates.Add((Join-Path $root 'Program Files (x86)\Steam\steamapps\common\Easy Red 2'))
}
foreach ($cand in ($candidates | Select-Object -Unique)) {
    if (-not [string]::IsNullOrWhiteSpace($cand) -and (Test-Path (Join-Path $cand 'Easy Red 2.exe'))) {
        Write-Output $cand
        break
    }
}
