@echo off
chcp 65001 >nul 2>&1

echo ============================================
echo   AudioRoleExtractor Setup
echo ============================================
echo.

REM Check Python - try PATH first, then search common locations
echo [1/4] Checking Python installation...
set PYTHON_CMD=
python --version >nul 2>&1
if %ERRORLEVEL% equ 0 (
    set PYTHON_CMD=python
    goto :python_found
)
REM Search common install locations
for %%V in (312 311 310 39) do (
    if exist "%LOCALAPPDATA%\Programs\Python\Python%%V\python.exe" (
        set PYTHON_CMD=%LOCALAPPDATA%\Programs\Python\Python%%V\python.exe
        goto :python_found
    )
)
if exist "C:\Python312\python.exe" set PYTHON_CMD=C:\Python312\python.exe
if exist "C:\Python311\python.exe" set PYTHON_CMD=C:\Python311\python.exe
if exist "C:\Python310\python.exe" set PYTHON_CMD=C:\Python310\python.exe
if exist "C:\Python39\python.exe" set PYTHON_CMD=C:\Python39\python.exe
:python_found
if "%PYTHON_CMD%"=="" (
    echo ERROR: Python not found. Please install Python 3.9+ from https://www.python.org/
    echo Make sure to check "Add Python to PATH" during installation.
    pause
    exit /b 1
)
for /f "tokens=2 delims= " %%v in ('%PYTHON_CMD% --version 2^>^&1') do set PYVER=%%v
echo   Python %PYVER% found at: %PYTHON_CMD%

REM Create virtual environment
echo.
echo [2/4] Creating virtual environment...
if not exist "venv\Scripts\activate.bat" goto :create_venv

REM Validate existing venv by trying to run python
venv\Scripts\python.exe --version >nul 2>&1
if %ERRORLEVEL% equ 0 (
    echo   Virtual environment already exists and is valid.
    goto :venv_done
)
echo   WARNING: Existing venv is broken! Recreating...
rmdir /s /q venv

:create_venv
if exist "venv" rmdir /s /q venv
"%PYTHON_CMD%" -m venv venv
if errorlevel 1 (
    echo ERROR: Failed to create virtual environment.
    echo Try running: "%PYTHON_CMD%" -m venv venv
    pause
    exit /b 1
)
echo   Virtual environment created.
:venv_done

REM Activate and install PyTorch
call venv\Scripts\activate.bat

echo.
echo [3/4] Installing PyTorch (this may take a few minutes)...
REM Check if NVIDIA GPU is available
nvidia-smi >nul 2>&1
if %ERRORLEVEL% equ 0 (
    echo   NVIDIA GPU detected. Installing PyTorch with CUDA support...
    pip install torch torchaudio -q
) else (
    echo   No NVIDIA GPU detected. Installing CPU version of PyTorch...
    pip install torch torchaudio --index-url https://download.pytorch.org/whl/cpu -q
)
if errorlevel 1 (
    echo ERROR: Failed to install PyTorch.
    pause
    exit /b 1
)
echo   PyTorch installed.

REM Install other dependencies
echo.
echo [4/4] Installing other dependencies...
pip install -r requirements.txt -q
if %ERRORLEVEL% neq 0 (
    echo ERROR: Failed to install dependencies.
    pause
    exit /b 1
)
echo   Dependencies installed.

echo.
echo ============================================
echo   Setup complete!
echo ============================================
echo.
echo IMPORTANT: Before first use, you need to:
echo.
echo 1. Create a free HuggingFace account at:
echo    https://huggingface.co/join
echo.
echo 2. Accept model agreements (free):
echo    - https://huggingface.co/pyannote/speaker-diarization-3.1
echo    - https://huggingface.co/pyannote/segmentation
echo.
echo 3. Create an access token at:
echo    https://huggingface.co/settings/tokens
echo.
echo 4. Run with: run.bat video.mp4 output_dir --hf_token hf_xxxxx
echo    Or set HF_TOKEN environment variable.
echo.
pause
