using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using videoBruteForce.Utils;

namespace videoBruteForce.Core
{
    /// <summary>
    /// 一帧的数字流编码结果：R-block + G-block + B-block 连续 ASCII 数字。
    /// 不含任何分隔符 / 换行，下游按固定长度顺序拼接即可。
    /// </summary>
    public sealed class EncodedFrame
    {
        public int Index;
        public byte[] Digits;   // ASCII '0'..'9'
        public int Length;
        public ushort Crc;       // 帧数据 CRC-16 校验
    }

    /// <summary>
    /// 像素→数字流编码器。
    /// 编码规则：每个像素 R/G/B 通道分别编码为 3 位数字 (000..255)。
    /// 帧内布局：先 R 通道全部像素 (width*height*3 数字)，再 G，再 B。
    /// 使用 ArrayPool + Span + 查找表，避免任何字符串拼接。
    /// </summary>
    public class ChannelEncoder
    {
        private readonly bool _useRLE;

        public ChannelEncoder(bool useRLE = false) { _useRLE = useRLE; }

        /// <summary>从 input channel 读取帧，编码后写入 output channel。</summary>
        public async Task RunAsync(
            Channel<FrameData> input,
            Channel<EncodedFrame> output,
            CancellationToken ct)
        {
            try
            {
                await foreach (var frame in input.Reader.ReadAllAsync(ct))
                {
                    var enc = EncodeFrame(frame);
                    await output.Writer.WriteAsync(enc, ct);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                output.Writer.TryComplete();
            }
        }

        public EncodedFrame EncodeFrame(FrameData frame)
        {
            int w = frame.Width, h = frame.Height;
            int pixelCount = w * h;
            int digitLen = pixelCount * 9; // 每像素 9 数字 (R3 G3 B3)
            byte[] digits = new byte[digitLen];

            ReadOnlySpan<byte> src = frame.Rgb;
            int rOff = 0;
            int gOff = pixelCount * 3;
            int bOff = pixelCount * 6;

            // src 是 interleaved RGB24: R0 G0 B0 R1 G1 B1 ...
            // 拆分到三段平面式数字流
            int srcIdx = 0;
            for (int p = 0; p < pixelCount; p++)
            {
                FastMath.To3DigitBytes(src[srcIdx++]).CopyTo(new Span<byte>(digits, rOff, 3));
                FastMath.To3DigitBytes(src[srcIdx++]).CopyTo(new Span<byte>(digits, gOff, 3));
                FastMath.To3DigitBytes(src[srcIdx++]).CopyTo(new Span<byte>(digits, bOff, 3));
                rOff += 3; gOff += 3; bOff += 3;
            }

            ushort crc = FastMath.Crc16(new ReadOnlySpan<byte>(digits, 0, digitLen));
            return new EncodedFrame
            {
                Index = frame.Index,
                Digits = digits,
                Length = digitLen,
                Crc = crc
            };
        }
    }
}
