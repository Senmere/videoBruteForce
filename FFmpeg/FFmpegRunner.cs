using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace videoBruteForce.FFmpeg
{
    /// <summary>
    /// FFmpeg/ffprobe 进程封装：
    ///  - 自动检测 ffmpeg.exe 是否在 PATH 中；
    ///  - 不存在时生成 install_ffmpeg.bat 提示用户安装；
    ///  - 提供视频探测、帧抽取（输出 rawvideo RGB24 到 stdout 流）、
    ///    从 raw 字节流合成视频的三类核心调用。
    /// </summary>
    public class FFmpegRunner
    {
        public const string FFmpegExe = "ffmpeg.exe";
        public const string FFprobeExe = "ffprobe.exe";

        private static string _ffmpegPath;
        private static string _ffprobePath;
        private static bool? _existsCache;

        /// <summary>自包含 ffmpeg 目录（程序目录下的 ffmpeg\bin）。</summary>
        public static string SelfContainedBinDir =>
            Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin");

        /// <summary>当前解析到的 ffmpeg.exe 完整路径。</summary>
        public static string FFmpegFullPath => _ffmpegPath ?? FFmpegExe;
        public static string FFprobeFullPath => _ffprobePath ?? FFprobeExe;

        /// <summary>解析 ffmpeg / ffprobe 路径：先自包含目录，再 PATH。</summary>
        public static bool ResolvePaths()
        {
            if (_existsCache.HasValue) return _existsCache.Value;

            string ffm = Path.Combine(SelfContainedBinDir, FFmpegExe);
            string ffp = Path.Combine(SelfContainedBinDir, FFprobeExe);

            if (File.Exists(ffm) && File.Exists(ffp))
            {
                _ffmpegPath = ffm;
                _ffprobePath = ffp;
                _existsCache = true;
                return true;
            }

            // 回退 PATH
            if (ProbeExecutable(FFmpegExe, "-version") &&
                ProbeExecutable(FFprobeExe, "-version"))
            {
                _ffmpegPath = FFmpegExe;
                _ffprobePath = FFprobeExe;
                _existsCache = true;
                return true;
            }

            _existsCache = false;
            return false;
        }

        /// <summary>检测 ffmpeg 是否可用。</summary>
        public static bool Exists() => ResolvePaths();

        /// <summary>若 ffmpeg 不存在，在工作目录写入 install_ffmpeg.bat。</summary>
        public static bool EnsureFFmpeg(Action<string> onMissing = null)
        {
            if (Exists()) return true;
            string batPath = Path.Combine(AppContext.BaseDirectory, "install_ffmpeg.bat");
            if (!File.Exists(batPath))
            {
                File.WriteAllText(batPath, InstallBatContent);
            }
            onMissing?.Invoke(batPath);
            return false;
        }

        private static bool ProbeExecutable(string exe, string arg)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, arg)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) return false;
                if (!p.WaitForExit(3000)) { try { p.Kill(); } catch { } }
                return p.ExitCode == 0 || p.ExitCode == 1;
            }
            catch
            {
                return false;
            }
        }

        public static string RunFFmpegCapture(string args)
        {
            ResolvePaths();
            var psi = new ProcessStartInfo(_ffmpegPath ?? FFmpegExe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return "";
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            return output;
        }

        /// <summary>启动 ffmpeg 将视频转码为 rawvideo RGB24 并通过 stdout 输出。调用方读取 stdout 即可获得连续帧字节。</summary>
        public static Process StartExtractRawStream(string input, string hwaccel,
            out Stream stdout, Action<string> onLog = null)
        {
            string args = $"-y -hide_banner -loglevel error ";
            if (!string.IsNullOrEmpty(hwaccel) && hwaccel != "none")
                args += $"-hwaccel {hwaccel} ";
            args += $"-i \"{input}\" -f rawvideo -pix_fmt rgb24 -an -";
            return Start(args, out stdout, onLog);
        }

        /// <summary>启动 ffmpeg 提取音频 PCM 流（s16le interleaved）到 stdout。</summary>
        public static Process StartExtractAudioStream(string input,
            out Stream stdout, Action<string> onLog = null)
        {
            string args = $"-y -hide_banner -v warning -i \"{input}\" " +
                $"-f s16le -vn -";
            onLog?.Invoke($"[ffmpeg 音频] {args}");
            return Start(args, out stdout, onLog);
        }

        /// <summary>合并视频和音频到单一文件（调用 ffmpeg concat/demux）。</summary>
        public static void MergeVideoAudio(string videoPath, string audioPath, string outputPath,
            Action<string> onLog = null)
        {
            string args = $"-y -hide_banner -loglevel error -i \"{videoPath}\" -i \"{audioPath}\" " +
                $"-c:v copy -c:a aac -map 0:v:0 -map 1:a:0 -shortest \"{outputPath}\"";

            onLog?.Invoke($"[ffmpeg 合并] {args}");

            var psi = new ProcessStartInfo(FFmpegFullPath, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var p = Process.Start(psi);
            if (p == null)
            {
                onLog?.Invoke("[ffmpeg 合并] 启动失败");
                return;
            }

            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(60000);

            if (!string.IsNullOrWhiteSpace(stderr))
                onLog?.Invoke($"[ffmpeg 合并 stderr] {stderr.Trim()}");
            if (p.ExitCode != 0)
                onLog?.Invoke($"[ffmpeg 合并] 退出码: {p.ExitCode}");

            if (p.ExitCode == 0 && File.Exists(outputPath))
            {
                try
                {
                    File.Delete(videoPath);
                    File.Delete(audioPath);
                    File.Move(outputPath, videoPath);
                    onLog?.Invoke($"[ffmpeg 合并] 完成: {videoPath}");
                }
                catch (Exception ex)
                {
                    onLog?.Invoke($"[ffmpeg 合并] 替换文件失败: {ex.Message}，合并文件在: {outputPath}");
                }
            }
        }

        /// <summary>启动 ffmpeg 接收 stdin rawvideo RGB24 字节流并合成视频文件。</summary>
        public static Process StartBuildVideoFromStream(string output, int width, int height, int fpsNum, int fpsDen,
            string encoder, out Stream stdin, Action<string> onLog = null)
        {
            double fps = fpsDen == 0 ? 25.0 : (double)fpsNum / Math.Max(1, fpsDen);
            string fpsArg = fps.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            string args = $"-y -hide_banner -loglevel error -f rawvideo -pix_fmt rgb24 " +
                $"-s {width}x{height} -r {fpsArg} -i - -c:v {encoder} -pix_fmt yuv420p \"{output}\"";
            return StartWithStdin(args, out stdin, onLog);
        }

        /// <summary>启动 ffmpeg 接收 stdin PCM s16le 字节流并合成音频文件。</summary>
        public static Process StartBuildAudioFromStream(string output, int sampleRate, int channels,
            string codec, out Stream stdin, Action<string> onLog = null)
        {
            string args = $"-y -hide_banner -loglevel error -f s16le -ar {sampleRate} -ac {channels} -i - " +
                $"-c:a {codec} \"{output}\"";
            return StartWithStdin(args, out stdin, onLog);
        }

        private static Process Start(string args, out Stream stdout, Action<string> onLog)
        {
            ResolvePaths();
            var psi = new ProcessStartInfo(_ffmpegPath ?? FFmpegExe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (onLog != null)
            {
                p.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data != null) onLog(e.Data);
                };
            }
            p.Start();
            p.BeginErrorReadLine();
            stdout = p.StandardOutput.BaseStream;
            return p;
        }

        private static Process StartWithStdin(string args, out Stream stdin, Action<string> onLog)
        {
            ResolvePaths();
            var psi = new ProcessStartInfo(_ffmpegPath ?? FFmpegExe, args)
            {
                RedirectStandardInput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (onLog != null)
            {
                p.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data != null) onLog(e.Data);
                };
            }
            p.Start();
            p.BeginErrorReadLine();
            stdin = p.StandardInput.BaseStream;
            return p;
        }

        public const string InstallBatContent = @"@echo off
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

set ""URL=https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip""
set ""DEST=%~dp0ffmpeg""

if exist ""%DEST%\bin\ffmpeg.exe"" (
  echo 检测到已安装 ffmpeg: %DEST%\bin\ffmpeg.exe
  echo 如要重新安装，请先删除 %DEST% 目录。
  echo.
  pause
  exit /b 0
)

if not exist ""%DEST%"" mkdir ""%DEST%""

set ""ZIP=%TEMP%\vb_ffmpeg.zip""

echo [1/3] 正在下载 ffmpeg release essentials (约 80MB)...
echo       URL: %URL%
powershell -NoProfile -Command ""$ProgressPreference='SilentlyContinue'; [Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12; Invoke-WebRequest -Uri '%URL%' -OutFile '%ZIP%'""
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
powershell -NoProfile -Command ""$ProgressPreference='SilentlyContinue'; Expand-Archive -Path '%ZIP%' -DestinationPath '%DEST%' -Force""
if errorlevel 1 (
  echo [错误] 解压失败！
  pause
  exit /b 1
)

echo [3/3] 整理目录结构...
for /d %%D in (""%DEST%\ffmpeg-*"") do (
  if exist ""%%D\bin\ffmpeg.exe"" (
    xcopy /E /I /Y ""%%D\bin"" ""%DEST%\bin"" >nul
    xcopy /E /I /Y ""%%D\presets"" ""%DEST%\presets"" >nul 2>nul
    if exist ""%%D\LICENSE"" copy /Y ""%%D\LICENSE"" ""%DEST%\LICENSE"" >nul
    rmdir /S /Q ""%%D""
    goto :done_extract
  )
)
:done_extract

del /Q ""%ZIP%"" 2>nul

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
";
    }
}
