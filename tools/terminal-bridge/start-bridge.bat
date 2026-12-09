@echo off
chcp 65001 >nul
title Poli-Valko Terminal Bridge (127.0.0.1:17440)
cd /d "%~dp0"

where node >nul 2>nul
if errorlevel 1 (
  echo.
  echo [ПОМИЛКА] На цьому комп'ютері не встановлено Node.js.
  echo Завантажте LTS-версію з https://nodejs.org, встановіть і запустіть цей файл ще раз.
  echo.
  pause
  exit /b 1
)

echo Запуск Poli-Valko Terminal Bridge...
node server.mjs
pause
