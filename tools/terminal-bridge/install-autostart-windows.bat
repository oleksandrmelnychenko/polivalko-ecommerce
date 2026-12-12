@echo off
chcp 65001 >nul
setlocal EnableExtensions DisableDelayedExpansion
cd /d "%~dp0"

set "DIR=%~dp0"
if "%DIR:~-1%"=="\" set "DIR=%DIR:~0,-1%"

set "NODE_EXE="
for /f "delims=" %%I in ('where node 2^>nul') do (
  if not defined NODE_EXE (
    if /I not "%%~dpI"=="%~dp0" set "NODE_EXE=%%~fI"
  )
)

if not defined NODE_EXE (
  echo [ПОМИЛКА] Спочатку встановіть системний Node.js (LTS) з https://nodejs.org
  pause
  exit /b 1
)

echo "%DIR%" | find /I "\Downloads" >nul
if not errorlevel 1 (
  echo [УВАГА] Рекомендується перенести теку моста з Downloads у постійну папку, наприклад C:\polivalko-bridge
)

set "STARTUP=%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup"
set "VBS=%STARTUP%\PoliValko-Terminal-Bridge.vbs"
set "DIR_VBS=%DIR:"=""%"
set "NODE_VBS=%NODE_EXE:"=""%"
set "SCRIPT_VBS=%DIR_VBS%\server.mjs"

(
  echo Set WshShell = CreateObject("WScript.Shell"^)
  echo WshShell.CurrentDirectory = "%DIR_VBS%"
  echo WshShell.Run """%NODE_VBS%"" ""%SCRIPT_VBS%""", 0, False
) > "%VBS%"

echo [OK] Автозапуск додано у папку Startup:
echo      %VBS%
echo      Node.js: %NODE_EXE%
echo Запускаю міст у фоні просто зараз...
"%SystemRoot%\System32\wscript.exe" "%VBS%"
echo Готово! Скопіюйте токен із файлу bridge-token у консолі (Налаштування - Оплата й чеки - Банківські термінали).
pause
