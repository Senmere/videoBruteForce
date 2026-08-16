using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using videoBruteForce.FFmpeg;
using videoBruteForce.Utils;

namespace videoBruteForce.Core
{
    /// <summary>
    /// 一帧的原始数据：interleaved RGB24 字节流 (width*height*3 字节)。
    /// </summary>
    public sealed class FrameData
    {
        public int Index;
        public byte[] Rgb;
        public int Width;
        public int Height;
    }

    /// <summary>
    /// 视频元信息 (F 通道原始结构)。
    /// </summary>
    public sealed class VideoInfo
    {
        public int Width;
        public int Height;
        public int FpsNum = 25;
        public int FpsDen = 1;
        public double Fps => FpsDen == 0 ? 0 : (double)FpsNum / FpsDen;
        public long FrameCount;
        public string Codec = "h264";
        public string PixelFormat = "yuv420p";
        public string Encoder = "libx264";
        public bool HasNVENC;
        public bool HasCUDA;
        public bool HasQSV;

        public bool HasAudio;
        public int SampleRate;
        public int Channels;
        public long SampleCount;
        public string AudioCodec = "aac";
        public string AudioSampleFmt = "fltp";
    }

    /// <summary>
    /// 通过 ffmpeg 将视频转码为 rawvideo RGB24，从 stdout 流式读取帧字节，
    /// 并通过 Channel 推送给下游编码消费者。
    /// </summary>
    public class VideoFrameExtractor
    {
        /// <summary>使用 ffprobe 探测视频结构信息。</summary>
        public static VideoInfo Probe(string path, Action<string> onLog = null)
        {
            var info = new VideoInfo();
            if (!FileExists(path))
                throw new FileNotFoundException("视频文件不存在", path);

            FFmpegRunner.ResolvePaths();

            onLog?.Invoke($"[ffprobe] 路径: {FFmpegRunner.FFprobeFullPath}");

            if (!File.Exists(FFmpegRunner.FFprobeFullPath) &&
                !ProbeExecutable(FFmpegRunner.FFprobeFullPath, "-version"))
            {
                onLog?.Invoke($"[错误] ffprobe 路径无效或不存在: {FFmpegRunner.FFprobeFullPath}");
                throw new InvalidOperationException($"ffprobe 不可用: {FFmpegRunner.FFprobeFullPath}");
            }

            // 视频探测：用 -show_streams -show_format 最兼容，不用 -select_streams 和 -show_entries
            string videoArgs = $"-v error -of json -show_streams -show_format \"{path}\"";

            onLog?.Invoke($"[ffprobe] 命令: {FFmpegRunner.FFprobeFullPath} {videoArgs}");

            string videoOut = RunFFprobeAsync(videoArgs, onLog).GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(videoOut))
            {
                onLog?.Invoke("[错误] ffprobe 返回空输出，无法探测视频");
                return info;
            }

            onLog?.Invoke($"[ffprobe 输出] {videoOut.Trim()}");
            ParseProbeJson(videoOut, info, onLog);

            // 音频探测：从同一份 JSON 里提取音频流信息
            try
            {
                ParseAudioJson(videoOut, info, onLog);
            }
            catch (Exception ex)
            {
                onLog?.Invoke($"[音频] 探测异常（继续视频编码）: {ex.Message}");
            }

            return info;
        }

        /// <summary>异步读取 ffprobe 的 stdout/stderr，避免同步读取两条管道的死锁问题。</summary>
        private static async Task<string> RunFFprobeAsync(string args, Action<string> onLog)
        {
            var psi = new ProcessStartInfo(FFmpegRunner.FFprobeFullPath, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };

            Process p;
            try
            {
                p = Process.Start(psi);
                if (p == null) return "";
            }
            catch (Exception ex)
            {
                onLog?.Invoke($"[ffprobe 启动异常] {ex.Message}");
                return "";
            }

            try
            {
                var stdoutTask = p.StandardOutput.ReadToEndAsync();
                var stderrTask = p.StandardError.ReadToEndAsync();

                bool exited = p.WaitForExit(15000);
                if (!exited)
                {
                    onLog?.Invoke("[ffprobe] 进程超时15秒，强制终止");
                    try { p.Kill(); } catch { }
                }

                string stdout = await stdoutTask;
                string stderr = await stderrTask;

                if (!string.IsNullOrWhiteSpace(stderr))
                {
                    onLog?.Invoke($"[ffprobe stderr] {stderr.Trim()}");
                }
                if (p.ExitCode != 0)
                {
                    onLog?.Invoke($"[ffprobe] 退出码: {p.ExitCode}");
                }

                return stdout;
            }
            catch (Exception ex)
            {
                onLog?.Invoke($"[ffprobe 读取异常] {ex.Message}");
                return "";
            }
            finally
            {
                p.Dispose();
            }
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
            catch { return false; }
        }

        /// <summary>简易 JSON 解析，从 ffprobe 视频流输出提取 width/height/r_frame_rate 等。</summary>
        private static void ParseProbeJson(string json, VideoInfo info, Action<string> onLog)
        {
            try
            {
                info.Width = ExtractInt(json, "width");
                info.Height = ExtractInt(json, "height");
                ParseFrameRate(ExtractString(json, "r_frame_rate"), info);
                if (info.FpsNum == 0 || info.FpsDen == 0)
                {
                    ParseFrameRate(ExtractString(json, "avg_frame_rate"), info);
                }

                info.FrameCount = ExtractLong(json, "nb_frames");
                if (info.FrameCount <= 0)
                {
                    double dur = ExtractDouble(json, "duration");
                    if (dur > 0 && info.Fps > 0)
                    {
                        info.FrameCount = (long)(dur * info.Fps);
                        onLog?.Invoke($"[ffprobe 解析] 帧数从 duration×fps 估算: {info.FrameCount}");
                    }
                }

                string codec = ExtractString(json, "codec_name");
                if (!string.IsNullOrEmpty(codec)) info.Codec = codec;
                string pixFmt = ExtractString(json, "pix_fmt");
                if (!string.IsNullOrEmpty(pixFmt)) info.PixelFormat = pixFmt;

                onLog?.Invoke($"[ffprobe 解析] W={info.Width} H={info.Height} fps={info.Fps:F3} frames={info.FrameCount} codec={info.Codec} pix={info.PixelFormat}");
            }
            catch (Exception ex)
            {
                onLog?.Invoke($"[ffprobe 解析异常] {ex.Message}");
            }
        }

        /// <summary>从 ffprobe 音频流输出提取采样率/声道/编解码器等。</summary>
        private static void ParseAudioJson(string json, VideoInfo info, Action<string> onLog)
        {
            try
            {
                info.SampleRate = ExtractInt(json, "sample_rate");
                info.Channels = ExtractInt(json, "channels");

                // 音频 codec_name 需要从音频流中提取，不能直接取第一个 codec_name（那是视频的）
                // 先找到 "sample_rate" 的位置，然后从它之后找 "codec_name"
                int audioPos = json.IndexOf("\"sample_rate\"", StringComparison.Ordinal);
                string audioCodec = "";
                string audioSampleFmt = "";
                if (audioPos > 0)
                {
                    audioCodec = ExtractString(json, "codec_name", audioPos);
                    audioSampleFmt = ExtractString(json, "sample_fmt", audioPos);
                }

                if (info.SampleRate > 0 && info.Channels > 0)
                {
                    info.HasAudio = true;
                    if (!string.IsNullOrEmpty(audioCodec)) info.AudioCodec = audioCodec;
                    if (!string.IsNullOrEmpty(audioSampleFmt)) info.AudioSampleFmt = audioSampleFmt;

                    long nbSamples = ExtractLong(json, "nb_samples");
                    if (nbSamples > 0)
                    {
                        info.SampleCount = nbSamples;
                    }
                    else
                    {
                        double dur = ExtractDouble(json, "duration");
                        if (dur > 0 && info.SampleRate > 0)
                        {
                            info.SampleCount = (long)(dur * info.SampleRate);
                        }
                    }

                    onLog?.Invoke($"[ffprobe 音频解析] sr={info.SampleRate} ch={info.Channels} codec={info.AudioCodec} samples={info.SampleCount} fmt={info.AudioSampleFmt}");
                }
                else
                {
                    onLog?.Invoke("[ffprobe 音频解析] 未检测到有效音频参数");
                }
            }
            catch (Exception ex)
            {
                onLog?.Invoke($"[ffprobe 音频解析异常] {ex.Message}");
            }
        }

        private static int ExtractInt(string json, string key)
        {
            string s = ExtractString(json, key);
            return int.TryParse(s, out int v) ? v : 0;
        }

        private static long ExtractLong(string json, string key)
        {
            string s = ExtractString(json, key);
            return long.TryParse(s, out long v) ? v : 0;
        }

        private static double ExtractDouble(string json, string key)
        {
            string s = ExtractString(json, key);
            return double.TryParse(s, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : 0;
        }

        /// <summary>从 JSON 字符串中提取 key 对应的字符串值（去除引号）。</summary>
        private static string ExtractString(string json, string key)
        {
            return ExtractString(json, key, 0);
        }

        private static string ExtractString(string json, string key, int startIndex)
        {
            string pattern = "\"" + key + "\"";
            int idx = json.IndexOf(pattern, startIndex, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return "";
            int colon = json.IndexOf(':', idx + pattern.Length);
            if (colon < 0) return "";
            int i = colon + 1;
            while (i < json.Length && (json[i] == ' ' || json[i] == '\t')) i++;
            if (i >= json.Length) return "";
            if (json[i] == '"')
            {
                int end = json.IndexOf('"', i + 1);
                if (end < 0) return "";
                return json.Substring(i + 1, end - i - 1);
            }
            else
            {
                int end = i;
                while (end < json.Length && json[end] != ',' && json[end] != '}' && json[end] != '\n' && json[end] != '\r')
                    end++;
                return json.Substring(i, end - i).Trim();
            }
        }

        private static void ParseFrameRate(string rate, VideoInfo info)
        {
            if (string.IsNullOrEmpty(rate) || rate == "N/A" || rate == "0/0")
            {
                if (info.FpsNum == 0)
                {
                    info.FpsNum = 25;
                    info.FpsDen = 1;
                }
                return;
            }
            int slash = rate.IndexOf('/');
            if (slash > 0)
            {
                int.TryParse(rate.Substring(0, slash), out info.FpsNum);
                int.TryParse(rate.Substring(slash + 1), out info.FpsDen);
                if (info.FpsDen == 0) info.FpsDen = 1;
            }
            else if (double.TryParse(rate, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out double fps))
            {
                info.FpsNum = (int)Math.Round(fps * 1000);
                info.FpsDen = 1000;
            }
        }

        private static bool FileExists(string path) => System.IO.File.Exists(path);

        /// <summary>
        /// 启动 ffmpeg 抽帧并把帧写入 Channel。支持断点续传：
        /// 当 skipFrames>0 时先丢弃前 skipFrames 帧再开始推送。
        /// onLog 接收 ffmpeg stderr 输出，用于诊断问题。
        /// </summary>
        public static async Task ExtractToChannelAsync(
            string path,
            VideoInfo info,
            Channel<FrameData> channel,
            string hwaccel,
            int skipFrames,
            Action<string> onLog,
            CancellationToken ct)
        {
            int frameSize = info.Width * info.Height * 3;
            if (frameSize <= 0)
            {
                onLog?.Invoke($"[错误] 无效帧大小: {frameSize} (W={info.Width} H={info.Height})");
                channel.Writer.TryComplete();
                return;
            }
            Process p = null;
            Stream stdout = null;
            try
            {
                try
                {
                    p = FFmpegRunner.StartExtractRawStream(path, hwaccel, out stdout, onLog);
                }
                catch (Exception ex)
                {
                    onLog?.Invoke($"[错误] ffmpeg 启动失败: {ex.Message}");
                    channel.Writer.TryComplete();
                    return;
                }
                if (stdout == null)
                {
                    onLog?.Invoke("[错误] ffmpeg stdout 为 null");
                    channel.Writer.TryComplete();
                    return;
                }
                byte[] frameBuf = new byte[frameSize];
                int frameIndex = 0;
                int skip = Math.Max(0, skipFrames);

                while (!ct.IsCancellationRequested)
                {
                    bool ok;
                    try
                    {
                        ok = await stdout.TryReadExactAsync(frameBuf, ct);
                    }
                    catch (ObjectDisposedException)
                    {
                        // ffmpeg 已退出，stdout 被关闭
                        break;
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    if (!ok) break;
                    if (frameIndex < skip)
                    {
                        frameIndex++;
                        continue;
                    }
                    var frame = new FrameData
                    {
                        Index = frameIndex,
                        // 拷贝一份给下游，因为下一帧会复用同一缓冲
                        Rgb = (byte[])frameBuf.Clone(),
                        Width = info.Width,
                        Height = info.Height
                    };
                    await channel.Writer.WriteAsync(frame, ct);
                    frameIndex++;
                }
                // 若 ffprobe 没给出帧数 (某些容器)，则用实际抽出帧数补全
                if (info.FrameCount <= 0) info.FrameCount = frameIndex;
                onLog?.Invoke($"[信息] ffmpeg 抽帧完成，共 {frameIndex} 帧");
            }
            finally
            {
                channel.Writer.TryComplete();
                try
                {
                    if (p != null && !p.HasExited)
                    {
                        try { p.Kill(); } catch { }
                        if (!p.WaitForExit(2000)) { }
                    }
                    p?.Dispose();
                }
                catch { }
            }
        }
    }
}
