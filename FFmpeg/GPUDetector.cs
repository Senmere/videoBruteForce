using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace videoBruteForce.FFmpeg
{
    /// <summary>
    /// 检测系统中可用的硬件加速能力 (NVENC / CUDA / QSV)。
    /// 检测策略：
    ///   1. 优先通过 nvidia-smi 确认物理 GPU 存在（最可靠）。
    ///   2. 若 ffmpeg 可用，再用 -encoders / -hwaccels 列表 + 实际测试命令确认。
    ///   3. 最终结论以 ffmpeg 实际能运行为准，nvidia-smi 仅作为补充信息。
    /// 即使 ffmpeg 暂时找不到，也会返回 GPU 名称以便 UI 提示。
    /// </summary>
    public class GPUInfo
    {
        public bool HasNVENC { get; set; }
        public bool HasCUDA { get; set; }
        public bool HasQSV { get; set; }
        public bool HasNvidiaGPU { get; set; }
        public string GPUName { get; set; } = "(未检测到独立 GPU)";
        public string DriverVersion { get; set; } = "";

        /// <summary>返回建议使用的硬件解码加速器名称，传给 ffmpeg -hwaccel。</summary>
        public string PreferredHwAccel
        {
            get
            {
                if (HasNVENC && HasCUDA) return "cuda";
                if (HasQSV) return "qsv";
                return "auto";
            }
        }

        /// <summary>返回建议使用的视频编码器。</summary>
        public string PreferredEncoder
        {
            get
            {
                if (HasNVENC) return "h264_nvenc";
                if (HasQSV) return "h264_qsv";
                return "libx264";
            }
        }

        public string NvencTestError { get; set; } = "";

        public string Summary
        {
            get
            {
                string gpu = HasNvidiaGPU ? GPUName : GPUName;
                string status;
                if (HasNVENC)
                    status = "NVENC 已启用";
                else if (HasNvidiaGPU)
                    status = "检测到 NVIDIA 卡，但 NVENC 不可用 (" + (string.IsNullOrEmpty(NvencTestError) ? "未知原因" : NvencTestError) + ")";
                else
                    status = "无硬件加速";
                return $"NVENC={HasNVENC} CUDA={HasCUDA} QSV={HasQSV} | Encoder={PreferredEncoder} | {gpu} | {status}";
            }
        }
    }

    public static class GPUDetector
    {
        public static GPUInfo Detect()
        {
            var info = new GPUInfo();

            // 第一步：无论 ffmpeg 是否存在，先跑 nvidia-smi 确认物理 GPU
            TryQueryNvidiaSmi(info);

            // 第二步：若 ffmpeg 不可用，直接返回（至少能显示 GPU 名称）
            if (!FFmpegRunner.Exists())
            {
                return info;
            }

            // 第三步：用 ffmpeg -encoders 列表快速筛查
            try
            {
                string encoders = FFmpegRunner.RunFFmpegCapture("-encoders");
                bool encListHasNvenc = encoders.Contains("nvenc", StringComparison.OrdinalIgnoreCase);
                bool encListHasQsv = encoders.Contains("qsv", StringComparison.OrdinalIgnoreCase);

                string hwaccels = FFmpegRunner.RunFFmpegCapture("-hwaccels");
                info.HasCUDA = hwaccels.Contains("cuda", StringComparison.OrdinalIgnoreCase);

                // 第四步：最可靠——用 ffmpeg 实际测试一个 1 帧的 nvenc 编码命令
                if (encListHasNvenc && info.HasNvidiaGPU)
                {
                    info.HasNVENC = TestEncoder("h264_nvenc", out string errNvenc);
                    if (!info.HasNVENC)
                    {
                        info.NvencTestError = errNvenc;
                    }
                }
                if (encListHasQsv)
                {
                    info.HasQSV = TestEncoder("h264_qsv", out _);
                }
            }
            catch
            {
                // 检测异常不抛出
            }

            return info;
        }

        /// <summary>用生成 1 帧的黑色视频来测试编码器是否真正可用。返回 (是否成功, 错误信息)。</summary>
        private static bool TestEncoder(string encoderName, out string errorMessage)
        {
            errorMessage = "";
            try
            {
                string tmpFile = Path.Combine(Path.GetTempPath(), $"vbf_test_{Guid.NewGuid():N}.mp4");
                // 关键：使用 yuv420p 像素格式 + preset p1 + 1 帧 + -t 1 确保至少有 1 帧输入
                // 对于 GTX 1050 Ti (Pascal)，preset 范围是 p1-p7，默认 p4 即可
                string args =
                    $"-y -hide_banner -loglevel error -f lavfi " +
                    $"-i color=c=black:s=128x128:r=25 -t 1 " +
                    $"-c:v {encoderName} -preset p1 -pix_fmt yuv420p -frames:v 1 \"{tmpFile}\"";

                var psi = new ProcessStartInfo(FFmpegRunner.FFmpegFullPath, args)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) { errorMessage = "无法启动 ffmpeg"; return false; }
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit(10000);
                try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { }

                if (p.ExitCode == 0) return true;

                // 提取关键错误行
                string errLine = "";
                foreach (var line in err.Split('\n'))
                {
                    string l = line.Trim();
                    if (l.Length == 0) continue;
                    if (l.Contains("NVENC") || l.Contains("nvenc") || l.Contains("driver") ||
                        l.Contains("not enough") || l.Contains("failed") || l.Contains("Error") ||
                        l.Contains("error") || l.Contains("No capable") || l.Contains("no device"))
                    {
                        errLine = l;
                        break;
                    }
                }
                if (string.IsNullOrEmpty(errLine))
                {
                    var lines = err.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    errLine = lines.Length > 0 ? lines[lines.Length - 1].Trim() : "未知错误";
                }
                // 截断过长的消息
                if (errLine.Length > 120) errLine = errLine.Substring(0, 120) + "...";
                errorMessage = errLine;
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        private static void TryQueryNvidiaSmi(GPUInfo info)
        {
            string nvidiaSmiPath = FindNvidiaSmi();
            if (string.IsNullOrEmpty(nvidiaSmiPath)) return;

            try
            {
                var psi = new ProcessStartInfo(nvidiaSmiPath,
                    "--query-gpu=name,driver_version --format=csv,noheader")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) return;
                string line = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(3000)) { try { p.Kill(); } catch { } }
                if (!string.IsNullOrWhiteSpace(line))
                {
                    info.HasNvidiaGPU = true;
                    string[] lines = line.Trim().Split('\n');
                    string firstLine = lines[0].Trim();
                    int comma = firstLine.IndexOf(',');
                    if (comma > 0)
                    {
                        info.GPUName = firstLine.Substring(0, comma).Trim();
                        info.DriverVersion = firstLine.Substring(comma + 1).Trim();
                    }
                    else
                    {
                        info.GPUName = firstLine;
                    }
                }
            }
            catch
            {
                // 没有 NVIDIA 显卡或 nvidia-smi 不可用
            }
        }

        /// <summary>
        /// 查找 nvidia-smi 路径。
        /// 常规位置：C:\Windows\System32\nvidia-smi.exe 或 PATH 中。
        /// </summary>
        private static string FindNvidiaSmi()
        {
            string[] candidates = new[]
            {
                "nvidia-smi",
                @"C:\Windows\System32\nvidia-smi.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe")
            };
            foreach (var c in candidates)
            {
                try
                {
                    if (Path.IsPathRooted(c))
                    {
                        if (File.Exists(c)) return c;
                    }
                    else
                    {
                        // 简单探测：启动一次 --help
                        var psi = new ProcessStartInfo(c, "-L")
                        {
                            RedirectStandardOutput = true,
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };
                        using var p = Process.Start(psi);
                        if (p != null)
                        {
                            if (p.WaitForExit(2000) && p.ExitCode == 0)
                                return c;
                        }
                    }
                }
                catch { }
            }
            return null;
        }
    }
}
