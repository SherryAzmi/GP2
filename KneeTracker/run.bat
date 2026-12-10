@echo off
cd /d "%~dp0"
if not exist .venv\Scripts\python.exe (
    echo First run: installing MediaPipe, this takes a minute...
    py -3.12 -m venv .venv
    .venv\Scripts\python -m pip install -r requirements.txt
)
.venv\Scripts\python knee_tracker.py %*
pause
