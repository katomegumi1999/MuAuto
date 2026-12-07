@echo off
chcp 65001 >nul
title MuAuto - 图标更新与发布
echo 正在执行 MuAuto 图标更新并重新打包...
powershell -ExecutionPolicy Bypass -File "%~dp0update-icon.ps1"
if %ERRORLEVEL% EQU 0 (
    echo.
    echo 图标更新成功！按任意键退出...
) else (
    echo.
    echo 图标更新失败，请检查报错信息。按任意键退出...
)
pause >nul
