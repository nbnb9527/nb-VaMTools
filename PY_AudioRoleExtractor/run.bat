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
python "%~dp0extract.py" %*

if %ERRORLEVEL% neq 0 (
    echo.
    echo ERROR: Extraction failed. See error messages above.
    pause
    exit /b %ERRORLEVEL%
)

echo.
echo Done!
pause
