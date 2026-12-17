@echo off
chcp 65001 >nul
setlocal EnableDelayedExpansion

:: Check Admin privileges
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo 正在请求管理员权限以安装驱动与注册 ASIO 组件...
    powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

set "APP_DIR=%~dp0"
echo ====================================================
echo   USB DAC Studio - 驱动与 ASIO 一键安装
echo ====================================================
echo.

echo [1/3] 正在安装 drivers\ 目录下的所有 .inf 驱动包...
if exist "%APP_DIR%drivers" (
    pnputil /add-driver "%APP_DIR%drivers\*.inf" /subdirs /install
) else (
    echo [警告] 未找到 drivers\ 目录！
)

echo.
echo [2/3] 正在注册 asio\ 目录下的用户态 ASIO 组件...
if exist "%APP_DIR%asio\x64\BravoHDASIOW.dll" (
    regsvr32 /s "%APP_DIR%asio\x64\BravoHDASIOW.dll"
    reg add "HKLM\SOFTWARE\ASIO\BRAVO-HD" /v CLSID /t REG_SZ /d "{1AE7CCC5-BE2E-4D8A-8FC5-2B65664A08CF}" /f >nul
    reg add "HKLM\SOFTWARE\ASIO\BRAVO-HD" /v Driver /t REG_SZ /d "%APP_DIR%asio\x64\BravoHDASIOW.dll" /f >nul
    echo   已注册 64 位 BRAVO-HD ASIO
)
if exist "%APP_DIR%asio\x86\BravoHDASIOW.dll" (
    "%SystemRoot%\SysWOW64\regsvr32.exe" /s "%APP_DIR%asio\x86\BravoHDASIOW.dll"
    reg add "HKLM\SOFTWARE\WOW6432Node\ASIO\BRAVO-HD" /v CLSID /t REG_SZ /d "{75D781D6-22BD-48A6-A7C3-0A6E64F3364F}" /f >nul
    reg add "HKLM\SOFTWARE\WOW6432Node\ASIO\BRAVO-HD" /v Driver /t REG_SZ /d "%APP_DIR%asio\x86\BravoHDASIOW.dll" /f >nul
    echo   已注册 32 位 BRAVO-HD ASIO
)

echo.
echo [3/3] 正在绑定新版控制面板并重新扫描硬件...
reg add "HKCU\Software\ASIO\BRAVO-HD" /v ASIOCPL /t REG_SZ /d "%APP_DIR%\" /f >nul
reg delete "HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" /v BravoHDACPL /f >nul 2>&1
reg delete "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" /v BravoHDACPL /f >nul 2>&1
pnputil /scan-devices >nul

echo.
echo ====================================================
echo   安装完成！现在可以插入 USB 解码器并运行 BravoHDACPLUI.exe
echo   (未来可直接把其他品牌的合规 .inf 放入 drivers\ 后重跑本脚本)
echo ====================================================
pause
