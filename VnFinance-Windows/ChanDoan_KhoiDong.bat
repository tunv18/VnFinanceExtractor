@echo off
setlocal
cd /d "%~dp0"
set "VNFINANCE_LOG_DIR=%LOCALAPPDATA%\VnFinanceExtractor\logs"
if not exist "%VNFINANCE_LOG_DIR%" mkdir "%VNFINANCE_LOG_DIR%"
set "COREHOST_TRACE=1"
set "COREHOST_TRACEFILE=%VNFINANCE_LOG_DIR%\host.log"
"%~dp0VnFinanceExtractor.Desktop.exe"
echo Exit code: %ERRORLEVEL%
echo Logs: %VNFINANCE_LOG_DIR%
pause
endlocal
