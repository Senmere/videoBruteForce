@echo off
REM ============================================================
REM   install_ffmpeg.bat
REM   videoBruteForce 自包含 ffmpeg 安装脚本
REM   将 ffmpeg 解压到程序目录 ffmpeg\bin，无需修改系统 PATH
REM ============================================================
setlocal enabledelayedexpansion
echo.
echo ============================================================
echo   videoBruteForce - 自包含 FFmpeg 安装
echo   (包含 NVENC / CUDA 支持，无需修改 PATH)
echo ============================================================
echo.

set "URL=https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip"
set "DEST=%~dp0ffmpeg"

if exist "%DEST%\bin\ffmpeg.exe" (
  echo 检测到已安装 ffmpeg: %DEST%\bin\ffmpeg.exe
  echo 如要重新安装，请先删除 %DEST% 目录。
  echo.
  pause
  exit /b 0
)

if not exist "%DEST%" mkdir "%DEST%"

set "ZIP=%TEMP%\vb_ffmpeg.zip"

echo [1/3] 正在下载 ffmpeg release essentials (约 80MB)...
echo       URL: %URL%
powershell -NoProfile -Command "$ProgressPreference='SilentlyContinue'; [Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12; Invoke-WebRequest -Uri '%URL%' -OutFile '%ZIP%'"
if errorlevel 1 (
  echo.
  echo [错误] 下载失败！
  echo 请手动下载: %URL%
  echo 解压后将 ffmpeg-*-essentials_build\bin 下的 ffmpeg.exe 和 ffprobe.exe
  echo 复制到: %DEST%\bin\
  echo.
  pause
  exit /b 1
)

echo [2/3] 正在解压...
powershell -NoProfile -Command "$ProgressPreference='SilentlyContinue'; Expand-Archive -Path '%ZIP%' -DestinationPath '%DEST%' -Force"
if errorlevel 1 (
  echo [错误] 解压失败！
  pause
  exit /b 1
)

echo [3/3] 整理目录结构...
for /d %%D in ("%DEST%\ffmpeg-*") do (
  if exist "%%D\bin\ffmpeg.exe" (
    xcopy /E /I /Y "%%D\bin" "%DEST%\bin" >nul
    xcopy /E /I /Y "%%D\presets" "%DEST%\presets" >nul 2>nul
    if exist "%%D\LICENSE" copy /Y "%%D\LICENSE" "%DEST%\LICENSE" >nul
    rmdir /S /Q "%%D"
    goto :done_extract
  )
)
:done_extract

del /Q "%ZIP%" 2>nul

echo.
echo ============================================================
echo   安装完成！
echo   ffmpeg.exe 位置: %DEST%\bin\ffmpeg.exe
echo   ffprobe.exe 位置: %DEST%\bin\ffprobe.exe
echo ============================================================
echo.
echo 无需修改 PATH，直接重启 videoBruteForce 即可。
echo.
pause
