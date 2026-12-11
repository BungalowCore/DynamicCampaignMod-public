@echo off
rem Starts the editor's local server and opens it, so that an agent can work on it with you.
start "DCM Campaign Editor server" powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0serve.ps1"
timeout /t 2 /nobreak >nul
start "" http://localhost:8770/
