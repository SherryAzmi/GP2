@echo off
rem Builds the Windows app: dist\KneeTracker\KneeTracker.exe, plus KneeTracker_Windows.zip to copy to other PCs.
rem The 4 AI models in models\ are packed in, so the app needs no Python and no internet.
cd /d "%~dp0"
if not exist .venv\Scripts\python.exe (
    py -3.12 -m venv .venv
    .venv\Scripts\python -m pip install -r requirements.txt
)
.venv\Scripts\python -m pip install -q pyinstaller
for %%f in (models\*.onnx) do set FOUND=1
if not defined FOUND (
    echo models\ is empty: run the app once with run.bat so rtmlib downloads the models, then copy them in.
    pause
    exit /b 1
)
.venv\Scripts\python -m PyInstaller --noconfirm --clean --name KneeTracker --onedir --console ^
    --add-data "models;models" --collect-binaries onnxruntime knee_tracker.py || goto failed
powershell -NoProfile -Command "Compress-Archive -Path dist\KneeTracker -DestinationPath KneeTracker_Windows.zip -Force" || goto failed
echo.
echo Done: dist\KneeTracker\KneeTracker.exe and KneeTracker_Windows.zip
pause
exit /b 0
:failed
echo Build failed.
pause
exit /b 1
