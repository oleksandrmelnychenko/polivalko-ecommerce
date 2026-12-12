@echo off
chcp 65001 >nul
setlocal EnableExtensions DisableDelayedExpansion
title Poli-Valko Terminal Bridge (127.0.0.1:17440)
cd /d "%~dp0"

set "NODE_EXE="
for /f "delims=" %%I in ('where node 2^>nul') do (
  if not defined NODE_EXE (
    if /I not "%%~dpI"=="%~dp0" set "NODE_EXE=%%~fI"
  )
)

if not defined NODE_EXE (
  echo.
  echo [ПОМИЛКА] На цьому комп'ютері не встановлено системний Node.js.
  echo Завантажте LTS-версію з https://nodejs.org, встановіть і запустіть цей файл ще раз.
  echo.
  pause
  exit /b 1
)

echo Запуск Poli-Valko Terminal Bridge...
"%NODE_EXE%" "%~dp0server.mjs" %*
pause
