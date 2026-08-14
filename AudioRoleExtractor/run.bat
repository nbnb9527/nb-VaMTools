@echo off
chcp 65001 >nul 2>&1

REM AudioRoleExtractor run script
REM Usage: run.bat <video_path> <start_ms> <end_ms> <output_dir> <seg_name> [options]
REM Example: run.bat video.mp4 0 60000 ./output segment1 --hf_token hf_xxxxx

if "%~1"=="" goto :usage
if "%~2"=="" goto :usage
if "%~3"=="" goto :usage
if "%~4"=="" goto :usage
if "%~5"=="" goto :usage
goto :check_venv

:usage
echo Usage: run.bat ^<video_path^> ^<start_ms^> ^<end_ms^> ^<output_dir^> ^<seg_name^> [options]
echo.
echo Arguments:
echo   video_path       Path to the video file
echo   start_ms         Start time in milliseconds
echo   end_ms           End time in milliseconds
echo   output_dir       Output directory for WAV files
echo   seg_name         Segment name (prefix for output files)
echo.
echo Options:
echo   --hf_token TOKEN   HuggingFace token
echo   --device DEVICE    'cuda' or 'cpu'
echo   --f0_threshold HZ  Gender pitch threshold (default: 180)
echo.
echo Example:
echo   run.bat video.mp4 0 60000 ./output segment1 --hf_token hf_xxxxx
pause
exit /b 1

:check_venv
REM Check if venv exists
if not exist "venv\Scripts\activate.bat" (
    echo ERROR: Virtual environment not found. Please run setup.bat first.
    pause
    exit /b 1
)

REM Activate venv and run
call venv\Scripts\activate.bat
REM Use HuggingFace mirror if not already set
if not defined HF_ENDPOINT set HF_ENDPOINT=https://hf-mirror.com
REM Force unbuffered output so errors are always visible
set PYTHONUNBUFFERED=1
python -u "%~dp0extract.py" %*
set PYEXIT=%ERRORLEVEL%

if %PYEXIT% neq 0 goto :failed

echo.
echo Done!
pause
exit /b 0

:failed
echo.
echo ERROR: Extraction failed with exit code %PYEXIT%
if %PYEXIT% equ 2 echo   - Video file not found.
if %PYEXIT% equ 12 echo   - Python or dependency import error. Try re-running setup.bat.
if %PYEXIT% equ 13 echo   - extract.py not found. Check pythonScript path in AudioExtractor.json.
if %PYEXIT% equ 14 echo   - OUT OF MEMORY. Try processing shorter segments.
if %PYEXIT% equ 15 echo   - Unexpected error. Check traceback above.
if %PYEXIT% equ -1073741515 echo   - DLL load failed. May need to reinstall PyTorch.
if %PYEXIT% equ -1073741571 echo   - Process crashed - OOM or native error. Try shorter segments or 64-bit Python.
pause
exit /b %PYEXIT%
