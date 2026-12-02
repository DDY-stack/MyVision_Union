@echo off
chcp 65001 >nul
cd /d "%~dp0"
"C:\Users\txing\miniconda3\envs\anomalib\python.exe" app.py
pause
