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
    public sealed class AudioSampleData
    {
        public long Index;
        public byte[] Pcm;
        public int SampleCount;
        public int Channels;
        public int SampleRate;
    }

    public class AudioFrameExtractor
    {
        public static async Task ExtractToChannelAsync(
            string path,
            VideoInfo info,
            Channel<AudioSampleData> channel,
            int skipSamples,
            Action<string> onLog,
            CancellationToken ct)
        {
            if (!info.HasAudio)
            {
                onLog?.Invoke("[音频] 视频无音频流");
                channel.Writer.TryComplete();
                return;
            }

            int bytesPerSample = 2;
            int bytesPerFrame = bytesPerSample * info.Channels;
            int bufferFrames = 4096;
            int bufferSize = bufferFrames * bytesPerFrame;

            Process p = null;
            Stream stdout = null;
            try
            {
                try
                {
                    p = FFmpegRunner.StartExtractAudioStream(path, out stdout, onLog);
                }
                catch (Exception ex)
                {
                    onLog?.Invoke($"[错误] ffmpeg 音频提取启动失败: {ex.Message}");
                    channel.Writer.TryComplete();
                    return;
                }
                if (stdout == null)
                {
                    onLog?.Invoke("[错误] ffmpeg stdout 为 null");
                    channel.Writer.TryComplete();
                    return;
                }

                byte[] buf = new byte[bufferSize];
                long totalSamplesRead = 0;
                long skip = Math.Max(0, skipSamples);

                onLog?.Invoke($"[音频] 提取配置: sr={info.SampleRate} ch={info.Channels} bytesPerFrame={bytesPerFrame} buffer={bufferFrames} frames");

                while (!ct.IsCancellationRequested)
                {
                    int read;
                    try
                    {
                        read = await stdout.ReadAsync(buf, 0, bufferSize, ct);
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    if (read <= 0) break;

                    int samplesInBuffer = read / bytesPerFrame;
                    if (totalSamplesRead + samplesInBuffer <= skip)
                    {
                        totalSamplesRead += samplesInBuffer;
                        continue;
                    }

                    int skipInBuffer = (int)(skip - totalSamplesRead);
                    if (skipInBuffer > 0)
                    {
                        int skipBytes = skipInBuffer * bytesPerFrame;
                        read -= skipBytes;
                        if (read <= 0)
                        {
                            totalSamplesRead += samplesInBuffer;
                            continue;
                        }
                        byte[] trimmed = new byte[read];
                        Array.Copy(buf, skipBytes, trimmed, 0, read);
                        buf = trimmed;
                        totalSamplesRead += skipInBuffer;
                    }

                    int actualSamples = read / bytesPerFrame;
                    var sampleData = new AudioSampleData
                    {
                        Index = totalSamplesRead,
                        Pcm = (byte[])buf.Clone(),
                        SampleCount = actualSamples,
                        Channels = info.Channels,
                        SampleRate = info.SampleRate
                    };
                    await channel.Writer.WriteAsync(sampleData, ct);
                    totalSamplesRead += actualSamples;
                }

                if (info.SampleCount <= 0)
                    info.SampleCount = totalSamplesRead;
                onLog?.Invoke($"[音频] 提取完成，共 {totalSamplesRead} 采样");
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