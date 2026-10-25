@echo off
setlocal
title VnFinance Terminal - Boc Tach BCTC Thong Tu 200
cd /d "%~dp0"

echo ==========================================================
echo    VnFinance Terminal - Phan Mem Boc Tach BCTC Local
echo    Chuan muc ke toan Thong tu 200/2014/TT-BTC
echo ==========================================================
echo.

set "APP=%~dp0VnFinance-Windows\VnFinance.exe"
if not exist "%APP%" set "APP=%~dp0VnFinance-Windows\VnFinanceExtractor.Desktop.exe"

if not exist "%APP%" (
    set "APP=%~dp0src\VnFinanceExtractor.Desktop\bin\Debug\net8.0-windows10.0.19041.0\VnFinance.exe"
)

if not exist "%APP%" (
    echo Chua co ban bien dich, dang tu dong build lan dau...
    dotnet build "%~dp0src\VnFinanceExtractor.Desktop\VnFinanceExtractor.Desktop.csproj" -c Debug -v q --nologo
    if errorlevel 1 (
        echo.
        echo [LOI] Build that bai. Can cai .NET 8 SDK de chay tu ma nguon.
        pause
        exit /b 1
    )
)

echo Du lieu (SQLite, Excel, PDF) luu tai: %~dp0data
echo Danh sach ma tai bao cao:             %~dp0symbols_whatlists.txt
echo.
start "" "%APP%"
