@echo off
rem Double-click to install Ollama and download the default model (gemma4) for AgentDesk.
rem Pass other models as arguments, e.g.:  install-ollama.cmd -Models gemma3:12b,qwen3:8b
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-ollama.ps1" %*
echo.
pause
