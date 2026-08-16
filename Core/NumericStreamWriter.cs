using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using videoBruteForce.Utils;

namespace videoBruteForce.Core
{
    /// <summary>
    /// F 通道 (元数据 vmeta) 格式：纯数字、固定位置。
    /// 总长 65 位 ASCII 数字，无分隔符。
    ///   Width        (5)  + Height     (5)
    /// + FpsNum       (6)  + FpsDen     (6)
    /// + FrameCount   (8)
    /// + CodecId      (2)  + PixelFmtId (2) + EncoderId (2)
    /// + HasNVENC     (1)  + HasCUDA    (1)  + HasQSV    (1)
    /// + RLEFlag      (1)  + CRC16      (5)
    /// + HasAudio     (1)  + SampleRate (5)   + Channels  (2)
    /// + SampleCount  (10) + AudioCodecId (2)
    /// </summary>
    public static class VMetaFile
    {
        public const int TotalLength = 5 + 5 + 6 + 6 + 8 + 2 + 2 + 2 + 1 + 1 + 1 + 1 + 5 + 1 + 5 + 2 + 10 + 2;

        public static string CodecToId(string codec) => codec switch
        {
            "h264" => "01",
            "hevc" => "02",
            "mpeg4" => "03",
            "vp9" => "04",
            "av1" => "05",
            _ => "99"
        };

        public static string IdToCodec(string id) => id switch
        {
            "01" => "h264",
            "02" => "hevc",
            "03" => "mpeg4",
            "04" => "vp9",
            "05" => "av1",
            _ => "rawvideo"
        };

        public static string PixFmtToId(string pf) => pf switch
        {
            "rgb24" => "01",
            "yuv420p" => "02",
            "yuv422p" => "03",
            "yuv444p" => "04",
            _ => "99"
        };

        public static string IdToPixFmt(string id) => id switch
        {
            "01" => "rgb24",
            "02" => "yuv420p",
            "03" => "yuv422p",
            "04" => "yuv444p",
            _ => "yuv420p"
        };

        public static string EncoderToId(string enc) => enc switch
        {
            "libx264" => "01",
            "h264_nvenc" => "02",
            "h264_qsv" => "03",
            "hevc_nvenc" => "04",
            _ => "99"
        };

        public static string IdToEncoder(string id) => id switch
        {
            "01" => "libx264",
            "02" => "h264_nvenc",
            "03" => "h264_qsv",
            "04" => "hevc_nvenc",
            _ => "libx264"
        };

        public static string AudioCodecToId(string codec) => codec switch
        {
            "aac" => "01",
            "mp3" => "02",
            "pcm_s16le" => "03",
            "opus" => "04",
            "vorbis" => "05",
            "flac" => "06",
            _ => "99"
        };

        public static string IdToAudioCodec(string id) => id switch
        {
            "01" => "aac",
            "02" => "mp3",
            "03" => "pcm_s16le",
            "04" => "opus",
            "05" => "vorbis",
            "06" => "flac",
            _ => "aac"
        };

        /// <summary>将 VideoInfo 序列化为 65 位 ASCII 数字 (无分隔)。</summary>
        public static string ToDigitString(VideoInfo info, bool useRLE)
        {
            string s = string.Concat(
                info.Width.ToString("00000", CultureInfo.InvariantCulture),
                info.Height.ToString("00000", CultureInfo.InvariantCulture),
                info.FpsNum.ToString("000000", CultureInfo.InvariantCulture),
                info.FpsDen.ToString("000000", CultureInfo.InvariantCulture),
                info.FrameCount.ToString("00000000", CultureInfo.InvariantCulture),
                CodecToId(info.Codec),
                PixFmtToId(info.PixelFormat),
                EncoderToId(info.Encoder),
                info.HasNVENC ? "1" : "0",
                info.HasCUDA ? "1" : "0",
                info.HasQSV ? "1" : "0",
                useRLE ? "1" : "0",
                "00000",
                info.HasAudio ? "1" : "0",
                info.SampleRate.ToString("00000", CultureInfo.InvariantCulture),
                info.Channels.ToString("00", CultureInfo.InvariantCulture),
                info.SampleCount.ToString("0000000000", CultureInfo.InvariantCulture),
                AudioCodecToId(info.AudioCodec));
            return s;
        }

        /// <summary>从 ASCII 数字串解析 VideoInfo。</summary>
        public static VideoInfo Parse(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length < TotalLength)
                throw new InvalidDataException($"vmeta 长度不足: 期望 {TotalLength}, 实际 {s?.Length ?? 0}");
            var inv = CultureInfo.InvariantCulture;
            var info = new VideoInfo
            {
                Width = int.Parse(s.AsSpan(0, 5), inv),
                Height = int.Parse(s.AsSpan(5, 5), inv),
                FpsNum = int.Parse(s.AsSpan(10, 6), inv),
                FpsDen = int.Parse(s.AsSpan(16, 6), inv),
                FrameCount = long.Parse(s.AsSpan(22, 8), inv),
                Codec = IdToCodec(s.Substring(30, 2)),
                PixelFormat = IdToPixFmt(s.Substring(32, 2)),
                Encoder = IdToEncoder(s.Substring(34, 2)),
                HasNVENC = s[36] == '1',
                HasCUDA = s[37] == '1',
                HasQSV = s[38] == '1',
                HasAudio = s[45] == '1',
                SampleRate = int.Parse(s.AsSpan(46, 5), inv),
                Channels = int.Parse(s.AsSpan(51, 2), inv),
                SampleCount = long.Parse(s.AsSpan(53, 10), inv),
                AudioCodec = IdToAudioCodec(s.Substring(63, 2))
            };
            return info;
        }

        public static void Write(string path, VideoInfo info, bool useRLE)
        {
            File.WriteAllText(path, ToDigitString(info, useRLE));
        }

        public static VideoInfo Read(string path)
        {
            return Parse(File.ReadAllText(path).Trim());
        }
    }

    /// <summary>
    /// 数字流写入器：从 EncodedFrame channel 读取并流式写入 vnum 文件。
    /// 每帧 = 9*width*height 个 ASCII 数字连续拼接，无分隔符。
    /// 支持两种模式：
    ///   - 单文件模式 (默认)：R+G+B 三段顺序拼接，所有帧连成一个 .vnum
    ///   - 三通道独立模式：分别输出 _r.vnum / _g.vnum / _b.vnum 三个文件
    /// 支持断点续传：若指定 skipFrames>0，会以追加方式打开并跳过前 N 帧。
    /// </summary>
    public class NumericStreamWriter
    {
        public class Progress
        {
            public int FrameIndex;
            public long BytesWritten;
            public DateTime Start = DateTime.UtcNow;
        }

        public static async Task<Progress> WriteAsync(
            string path,
            Channel<EncodedFrame> input,
            Progress progress,
            IProgress<(int frame, long bytes, double fps)> reporter,
            bool splitChannels,
            int width,
            int height,
            CancellationToken ct)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            int pixelCount = width * height;
            int rLen = pixelCount * 3;
            int gLen = pixelCount * 3;
            int bLen = pixelCount * 3;

            if (!splitChannels)
            {
                return await WriteSingleFileAsync(path, input, progress, reporter, ct);
            }

            // 三通道独立文件模式
            string basePath = Path.Combine(
                Path.GetDirectoryName(path) ?? ".",
                Path.GetFileNameWithoutExtension(path));
            string ext = Path.GetExtension(path);
            string rPath = basePath + "_r" + ext;
            string gPath = basePath + "_g" + ext;
            string bPath = basePath + "_b" + ext;

            FileMode mode = (progress != null && progress.FrameIndex > 0)
                ? FileMode.Append : FileMode.Create;

            using var fsR = new FileStream(rPath, mode, FileAccess.Write,
                FileShare.None, bufferSize: 1 << 18, useAsync: true);
            using var fsG = new FileStream(gPath, mode, FileAccess.Write,
                FileShare.None, bufferSize: 1 << 18, useAsync: true);
            using var fsB = new FileStream(bPath, mode, FileAccess.Write,
                FileShare.None, bufferSize: 1 << 18, useAsync: true);

            int framesWritten = progress?.FrameIndex ?? 0;
            DateTime start = progress?.Start ?? DateTime.UtcNow;
            long totalBytes = 0;

            try
            {
                await foreach (var f in input.Reader.ReadAllAsync(ct))
                {
                    var mem = new ReadOnlyMemory<byte>(f.Digits, 0, f.Length);
                    await fsR.WriteAsync(mem.Slice(0, rLen), ct);
                    await fsG.WriteAsync(mem.Slice(rLen, gLen), ct);
                    await fsB.WriteAsync(mem.Slice(rLen + gLen, bLen), ct);
                    framesWritten = f.Index + 1;
                    totalBytes += f.Length;
                    if (reporter != null && (framesWritten % 5 == 0 || framesWritten < 10))
                    {
                        double elapsed = (DateTime.UtcNow - start).TotalSeconds;
                        double fps = elapsed > 0 ? framesWritten / elapsed : 0;
                        reporter.Report((framesWritten, totalBytes, fps));
                    }
                }
            }
            catch (OperationCanceledException) { }

            return new Progress
            {
                FrameIndex = framesWritten,
                BytesWritten = totalBytes,
                Start = start
            };
        }

        private static async Task<Progress> WriteSingleFileAsync(
            string path,
            Channel<EncodedFrame> input,
            Progress progress,
            IProgress<(int frame, long bytes, double fps)> reporter,
            CancellationToken ct)
        {
            FileMode mode = FileMode.Create;
            if (progress != null && progress.FrameIndex > 0)
                mode = FileMode.Append;

            using var fs = new FileStream(path, mode, FileAccess.Write,
                FileShare.None, bufferSize: 1 << 18, useAsync: true);

            int framesWritten = progress?.FrameIndex ?? 0;
            DateTime start = progress?.Start ?? DateTime.UtcNow;

            try
            {
                await foreach (var f in input.Reader.ReadAllAsync(ct))
                {
                    await fs.WriteAsync(new ReadOnlyMemory<byte>(f.Digits, 0, f.Length), ct);
                    framesWritten = f.Index + 1;
                    if (reporter != null && (framesWritten % 5 == 0 || framesWritten < 10))
                    {
                        double elapsed = (DateTime.UtcNow - start).TotalSeconds;
                        double fps = elapsed > 0 ? framesWritten / elapsed : 0;
                        reporter.Report((framesWritten, fs.Position, fps));
                    }
                }
            }
            catch (OperationCanceledException) { }

            return new Progress
            {
                FrameIndex = framesWritten,
                BytesWritten = fs.Position,
                Start = start
            };
        }

        public static async Task<long> WriteAudioAsync(
            string basePath,
            Channel<EncodedAudioBlock> input,
            long skipSamples,
            IProgress<(long samples, long bytes, double rate)> reporter,
            CancellationToken ct)
        {
            var dir = Path.GetDirectoryName(basePath) ?? ".";
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            string audioPath = Path.Combine(dir, Path.GetFileNameWithoutExtension(basePath) + "_aud.vnum");

            FileMode mode = skipSamples > 0 ? FileMode.Append : FileMode.Create;
            using var fs = new FileStream(audioPath, mode, FileAccess.Write,
                FileShare.None, bufferSize: 1 << 18, useAsync: true);

            long samplesWritten = skipSamples;
            DateTime start = DateTime.UtcNow;

            try
            {
                await foreach (var block in input.Reader.ReadAllAsync(ct))
                {
                    await fs.WriteAsync(new ReadOnlyMemory<byte>(block.Digits, 0, block.Length), ct);
                    samplesWritten = block.Index;
                    if (reporter != null && (samplesWritten % 20000 == 0 || samplesWritten < 50000))
                    {
                        double elapsed = (DateTime.UtcNow - start).TotalSeconds;
                        double rate = elapsed > 0 ? samplesWritten / elapsed : 0;
                        reporter.Report((samplesWritten, fs.Position, rate));
                    }
                }
            }
            catch (OperationCanceledException) { }

            return fs.Position;
        }
    }
}
