@echo off
rem Vaani one-step setup: downloads and checks the local models (speech-to-text, self brain, optional vision) and the
rem llama.cpp server, and creates the data folders. It never asks for or stores API keys: cloud brains
rem (OpenRouter, Gemini, Claude, OpenAI) are configured inside Vaani under Settings > Brain.
rem Usage:   setup\setup.cmd [options]      (run  setup\setup.cmd -Help  for the list)
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Setup-Vaani.ps1" %*
set RC=%ERRORLEVEL%
if not "%RC%"=="0" echo Setup finished with errors (exit code %RC%).
exit /b %RC%
