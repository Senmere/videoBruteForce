using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using videoBruteForce.Utils;

namespace videoBruteForce.Core
{
    /// <summary>
    /// 数字流读取器：从 vnum 文件流式读取 ASCII 数字流，
    /// 按 "帧大小 (9 * width * height)" 切分为 EncodedFrame 并推入 channel。
    /// 不一次性加载全部数据到内存。
    /// </summary>
    public class NumericStreamReader
    {
        private readonly int _width;
        private readonly int _height;
        private readonly long _frameCount;

        public NumericStreamReader(VideoInfo info)
        {
            _width = info.Width;
            _height = info.Height;
            _frameCount = info.FrameCount;
        }

        public int FrameDigitSize => _width * _height * 9;

        public async Task ReadToChannelAsync(
            string path,
            Channel<EncodedFrame> output,
            IProgress<(int frame, long totalBytes, double fps)> reporter,
            CancellationToken ct)
        {
            int frameDigits = FrameDigitSize;
            byte[] frameBuf = new byte[frameDigits];
            long totalBytes = new FileInfo(path).Length;
            int frameIndex = 0;
            DateTime start = DateTime.UtcNow;

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read, bufferSize: 1 << 18, useAsync: true);

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    bool ok = await fs.TryReadExactAsync(frameBuf, ct);
                    if (!ok) break;
                    // CRC 计算可在此进行，目前仅透传
                    var enc = new EncodedFrame
                    {
                        Index = frameIndex,
                        Digits = frameBuf,
                        Length = frameDigits
                    };
                    await output.Writer.WriteAsync(enc, ct);
                    frameIndex++;
                    if (reporter != null && (frameIndex % 5 == 0 || frameIndex < 10))
                    {
                        double elapsed = (DateTime.UtcNow - start).TotalSeconds;
                        double fps = elapsed > 0 ? frameIndex / elapsed : 0;
                        reporter.Report((frameIndex, totalBytes, fps));
                    }
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                output.Writer.TryComplete();
            }

            if (_frameCount > 0 && frameIndex < _frameCount)
            {
                // 文件不完整：已读取 {frameIndex}/{_frameCount} 帧
            }
        }
    }
}
