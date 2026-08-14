@echo off
REM Compile AudioExtractor.exe (with WinForms UI, Mode 1/2/3)
REM Requires .NET Framework csc.exe

set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe

echo Compiling AudioExtractor.cs...
"%CSC%" /nologo /optimize /target:winexe /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:AudioExtractor.exe AudioExtractor.cs

if %ERRORLEVEL% EQU 0 (
    echo SUCCESS: AudioExtractor.exe created
) else (
    echo FAILED: Compilation error
)
pause
