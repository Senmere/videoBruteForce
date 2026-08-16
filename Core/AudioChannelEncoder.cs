using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using videoBruteForce.Utils;

namespace videoBruteForce.Core
{
    public sealed class EncodedAudioBlock
    {
        public long Index;
        public byte[] Digits;
        public int Length;
        public ushort Crc;
    }

    public class AudioChannelEncoder
    {
        private const int BytesPerSample = 2;
        private const int DigitWidthPerSample = 5;

        public async Task RunAsync(
            Channel<AudioSampleData> input,
            Channel<EncodedAudioBlock> output,
            CancellationToken ct)
        {
            try
            {
                await foreach (var data in input.Reader.ReadAllAsync(ct))
                {
                    var enc = EncodeBlock(data);
                    await output.Writer.WriteAsync(enc, ct);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                output.Writer.TryComplete();
            }
        }

        public EncodedAudioBlock EncodeBlock(AudioSampleData data)
        {
            int digitLen = data.SampleCount * data.Channels * DigitWidthPerSample;
            byte[] digits = new byte[digitLen];

            ReadOnlySpan<byte> src = data.Pcm;
            int digitIdx = 0;

            for (int s = 0; s < data.SampleCount; s++)
            {
                for (int ch = 0; ch < data.Channels; ch++)
                {
                    int srcOff = (s * data.Channels + ch) * BytesPerSample;
                    short rawSample = BitConverter.ToInt16(src.Slice(srcOff, BytesPerSample));
                    int offsetSample = rawSample + 32768;
                    FastMath.To5DigitBytes(offsetSample).CopyTo(new Span<byte>(digits, digitIdx, DigitWidthPerSample));
                    digitIdx += DigitWidthPerSample;
                }
            }

            ushort crc = FastMath.Crc16(new ReadOnlySpan<byte>(digits, 0, digitLen));
            return new EncodedAudioBlock
            {
                Index = data.Index,
                Digits = digits,
                Length = digitLen,
                Crc = crc
            };
        }
    }
}