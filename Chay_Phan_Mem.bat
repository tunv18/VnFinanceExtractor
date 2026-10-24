@echo off
title VnFinance Terminal - He Thong Boc Tach BCTC Thong Tu 200
cd /d "%~dp0"
echo ========================================================
echo    VnFinance Terminal - He Thong Boc Tach BCTC Local
echo    Chuan Muc Ke Toan Thong Tu 200/2014/TT-BTC
echo ========================================================
echo Dang khoi dong giao dien phan mem Desktop...
start "" "%~dp0src\VnFinanceExtractor.Desktop\bin\Debug\net8.0-windows\VnFinanceExtractor.Desktop.exe"
