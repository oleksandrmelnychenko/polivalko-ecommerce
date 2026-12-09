@echo off
chcp 65001 >nul
cd /d "%~dp0"

where node >nul 2>nul
if errorlevel 1 (
  echo [ПОМИЛКА] Спочатку встановіть Node.js (LTS) з https://nodejs.org
  pause
  exit /b 1
)

set "STARTUP=%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup"
set "VBS=%STARTUP%\PoliValko-Terminal-Bridge.vbs"
set "DIR=%~dp0"
if "%DIR:~-1%"=="\" set "DIR=%DIR:~0,-1%"

(
  echo Set WshShell = CreateObject("WScript.Shell"^)
  echo WshShell.CurrentDirectory = "%DIR%"
  echo WshShell.Run "node server.mjs", 0, False
) > "%VBS%"

echo [OK] Автозапуск додано у папку Startup:
echo      %VBS%
echo Запускаю міст у фоні просто зараз...
wscript "%VBS%"
echo Готово! Тепер оновіть сторінку «POS-термінали» в консолі — статус стане «Онлайн».
pause
