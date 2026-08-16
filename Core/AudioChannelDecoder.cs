using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using videoBruteForce.Utils;

namespace videoBruteForce.Core
{
    public sealed class DecodedAudioBlock
    {
        public long Index;
        public byte[] Pcm;
        public int SampleCount;
        public int Channels;
        public int SampleRate;
    }

    public class AudioChannelDecoder
    {
        private const int BytesPerSample = 2;
        private const int DigitWidthPerSample = 5;

        public async Task RunAsync(
            Channel<EncodedAudioBlock> input,
            Channel<DecodedAudioBlock> output,
            int channels,
            int sampleRate,
            CancellationToken ct)
        {
            try
            {
                await foreach (var block in input.Reader.ReadAllAsync(ct))
                {
                    var dec = DecodeBlock(block, channels);
                    dec.SampleRate = sampleRate;
                    await output.Writer.WriteAsync(dec, ct);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                output.Writer.TryComplete();
            }
        }

        public DecodedAudioBlock DecodeBlock(EncodedAudioBlock block, int channels)
        {
            int sampleCount = block.Length / (DigitWidthPerSample * channels);
            int pcmLen = sampleCount * BytesPerSample * channels;
            byte[] pcm = new byte[pcmLen];

            ReadOnlySpan<byte> src = block.Digits;
            int srcIdx = 0;
            int dstIdx = 0;

            for (int s = 0; s < sampleCount; s++)
            {
                for (int ch = 0; ch < channels; ch++)
                {
                    int offsetSample = FastMath.Parse5Digit(src.Slice(srcIdx, DigitWidthPerSample));
                    short rawSample = (short)(offsetSample - 32768);
                    byte[] sampleBytes = BitConverter.GetBytes(rawSample);
                    pcm[dstIdx++] = sampleBytes[0];
                    pcm[dstIdx++] = sampleBytes[1];
                    srcIdx += DigitWidthPerSample;
                }
            }

            return new DecodedAudioBlock
            {
                Index = block.Index,
                Pcm = pcm,
                SampleCount = sampleCount,
                Channels = channels
            };
        }
    }
}