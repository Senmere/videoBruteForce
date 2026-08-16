using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using videoBruteForce.Utils;

namespace videoBruteForce.Core
{
    /// <summary>
    /// 解码后的一帧原始 RGB24 字节。
    /// </summary>
    public sealed class DecodedFrame
    {
        public int Index;
        public byte[] Rgb;   // width*height*3 interleaved RGB
    }

    /// <summary>
    /// 数字流→像素解码器。从 input channel 读取 EncodedFrame，
    /// 按 R-block/G-block/B-block 拆分数字，再按 3 位数字还原为字节，
    /// 输出 interleaved RGB24 字节流。
    /// </summary>
    public class ChannelDecoder
    {
        private readonly int _width;
        private readonly int _height;

        public ChannelDecoder(int width, int height)
        {
            _width = width;
            _height = height;
        }

        public async Task RunAsync(
            Channel<EncodedFrame> input,
            Channel<DecodedFrame> output,
            CancellationToken ct)
        {
            try
            {
                await foreach (var f in input.Reader.ReadAllAsync(ct))
                {
                    var rgb = DecodeFrame(f.Digits, f.Length);
                    await output.Writer.WriteAsync(new DecodedFrame { Index = f.Index, Rgb = rgb }, ct);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                output.Writer.TryComplete();
            }
        }

        /// <summary>从连续数字流还原一帧 RGB24 字节 (interleaved)。</summary>
        public byte[] DecodeFrame(byte[] digits, int length)
        {
            int pixelCount = _width * _height;
            int expected = pixelCount * 9;
            if (length < expected)
                throw new InvalidOperationException($"帧数据长度不足: 期望 {expected}, 实际 {length}");

            byte[] rgb = new byte[pixelCount * 3];
            ReadOnlySpan<byte> src = digits;

            int rOff = 0;
            int gOff = pixelCount * 3;
            int bOff = pixelCount * 6;

            int dstIdx = 0;
            for (int p = 0; p < pixelCount; p++)
            {
                rgb[dstIdx++] = (byte)FastMath.Parse3Digit(src.Slice(rOff, 3));
                rgb[dstIdx++] = (byte)FastMath.Parse3Digit(src.Slice(gOff, 3));
                rgb[dstIdx++] = (byte)FastMath.Parse3Digit(src.Slice(bOff, 3));
                rOff += 3; gOff += 3; bOff += 3;
            }
            return rgb;
        }
    }
}
