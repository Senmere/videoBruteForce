using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using videoBruteForce.Utils;

namespace videoBruteForce.Core
{
    public class NumericStreamAudioReader
    {
        private readonly VideoInfo _info;

        public NumericStreamAudioReader(VideoInfo info)
        {
            _info = info;
        }

        public async Task ReadToChannelAsync(
            string path,
            Channel<EncodedAudioBlock> output,
            IProgress<(long samples, long total, double rate)> reporter,
            CancellationToken ct)
        {
            if (!_info.HasAudio)
            {
                output.Writer.TryComplete();
                return;
            }

            string audioPath = File.Exists(path) ? path
                : Path.Combine(Path.GetDirectoryName(path) ?? ".",
                    Path.GetFileNameWithoutExtension(path) + "_aud.vnum");

            if (!File.Exists(audioPath))
            {
                output.Writer.TryComplete();
                return;
            }

            using var fs = new FileStream(audioPath, FileMode.Open, FileAccess.Read,
                FileShare.Read, bufferSize: 1 << 18, useAsync: true);

            int bytesPerSample = 5;
            int bytesPerFrame = bytesPerSample * _info.Channels;
            int bufferFrames = 4096;
            int bufferSize = bufferFrames * bytesPerFrame;

            byte[] buf = new byte[bufferSize];
            long totalSamples = 0;
            DateTime start = DateTime.UtcNow;

            while (!ct.IsCancellationRequested)
            {
                int read = await fs.ReadAsync(buf, 0, bufferSize, ct);
                if (read <= 0) break;

                int samplesInBuffer = read / bytesPerFrame;
                if (samplesInBuffer <= 0) break;

                var block = new EncodedAudioBlock
                {
                    Index = totalSamples,
                    Digits = new byte[read],
                    Length = read
                };
                Array.Copy(buf, block.Digits, read);

                await output.Writer.WriteAsync(block, ct);
                totalSamples += samplesInBuffer;

                if (reporter != null && (totalSamples % 20000 == 0 || totalSamples < 50000))
                {
                    double elapsed = (DateTime.UtcNow - start).TotalSeconds;
                    double rate = elapsed > 0 ? totalSamples / elapsed : 0;
                    reporter.Report((totalSamples, _info.SampleCount > 0 ? _info.SampleCount : totalSamples, rate));
                }
            }

            output.Writer.TryComplete();
        }
    }
}