using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using videoBruteForce.Core;
using videoBruteForce.FFmpeg;
using videoBruteForce.Utils;

namespace videoBruteForce.UI
{
    public class MainWindowViewModel : INotifyPropertyChanged
    {
        public ObservableCollection<string> Log { get; } = new ObservableCollection<string>();

        private string _inputPath = "";
        private string _outputPath = "";
        private string _gpuStatus = "尚未检测";
        private string _progressText = "0 / 0";
        private double _progressValue = 0;
        private string _fpsText = "0.0";
        private string _speedText = "0.00x";
        private bool _isProcessing;
        private bool _useNVENC = true;
        private bool _useRLE;
        private bool _useCRC = true;
        private string _encodeButtonText = "Encode";
        private string _etaText = "--:--";
        private string _bytesPerSecText = "0 B/s";
        private string _totalBytesText = "0 B";
        private string _audioInputPath = "";
        private ImageSource _previewImage;
        private string _logText = "";

        public string AudioInputPath
        {
            get => _audioInputPath;
            set { _audioInputPath = value; OnPropertyChanged(); }
        }

        public ImageSource PreviewImage
        {
            get => _previewImage;
            set { _previewImage = value; OnPropertyChanged(); }
        }

        public string LogText
        {
            get => _logText;
            set { _logText = value; OnPropertyChanged(); }
        }

        public string EtaText
        {
            get => _etaText;
            set { _etaText = value; OnPropertyChanged(); }
        }

        public string BytesPerSecText
        {
            get => _bytesPerSecText;
            set { _bytesPerSecText = value; OnPropertyChanged(); }
        }

        public string TotalBytesText
        {
            get => _totalBytesText;
            set { _totalBytesText = value; OnPropertyChanged(); }
        }

        public string InputPath
        {
            get => _inputPath;
            set { _inputPath = value; OnPropertyChanged(); }
        }

        public string OutputPath
        {
            get => _outputPath;
            set { _outputPath = value; OnPropertyChanged(); }
        }

        public string GPUStatus
        {
            get => _gpuStatus;
            set { _gpuStatus = value; OnPropertyChanged(); }
        }

        public string ProgressText
        {
            get => _progressText;
            set { _progressText = value; OnPropertyChanged(); }
        }

        public double ProgressValue
        {
            get => _progressValue;
            set { _progressValue = value; OnPropertyChanged(); }
        }

        public string FpsText
        {
            get => _fpsText;
            set { _fpsText = value; OnPropertyChanged(); }
        }

        public string SpeedText
        {
            get => _speedText;
            set { _speedText = value; OnPropertyChanged(); }
        }

        public bool IsProcessing
        {
            get => _isProcessing;
            set
            {
                _isProcessing = value;
                OnPropertyChanged();
                EncodeButtonText = value ? "Encode (运行中)" : "Encode";
                DecodeButtonText = value ? "Decode (运行中)" : "Decode";
            }
        }

        public bool UseNVENC
        {
            get => _useNVENC;
            set { _useNVENC = value; OnPropertyChanged(); }
        }

        public bool UseRLE
        {
            get => _useRLE;
            set { _useRLE = value; OnPropertyChanged(); }
        }

        public bool UseCRC
        {
            get => _useCRC;
            set { _useCRC = value; OnPropertyChanged(); }
        }

        public string EncodeButtonText
        {
            get => _encodeButtonText;
            set { _encodeButtonText = value; OnPropertyChanged(); }
        }

        private string _decodeButtonText = "Decode";
        public string DecodeButtonText
        {
            get => _decodeButtonText;
            set { _decodeButtonText = value; OnPropertyChanged(); }
        }

        public RelayCommand BrowseVideoCommand { get; }
        public RelayCommand BrowseOutputCommand { get; }
        public RelayCommand BrowseAudioCommand { get; }
        public RelayCommand EncodeCommand { get; }
        public RelayCommand DecodeCommand { get; }
        public RelayCommand DetectGPUCommand { get; }
        public RelayCommand ClearLogCommand { get; }

        private CancellationTokenSource _cts;
        private Task _runningTask;
        private DateTime _encodeStartTime = DateTime.UtcNow;

        private string FormatBytes(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F2} KB";
            if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F2} MB";
            return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        }

        private string FormatEta(double seconds)
        {
            if (double.IsInfinity(seconds) || double.IsNaN(seconds) || seconds < 0) return "--:--";
            if (seconds > 24 * 3600) return $"{(int)(seconds / 3600)}h+";
            int total = (int)seconds;
            int h = total / 3600;
            int m = (total % 3600) / 60;
            int s = total % 60;
            if (h > 0) return $"{h}:{m:00}:{s:00}";
            return $"{m:00}:{s:00}";
        }

        private GPUInfo _gpu;

        public MainWindowViewModel()
        {
            BrowseVideoCommand = new RelayCommand(_ => BrowseVideo());
            BrowseOutputCommand = new RelayCommand(_ => BrowseOutput());
            BrowseAudioCommand = new RelayCommand(_ => BrowseAudio());
            EncodeCommand = new RelayCommand(_ => Encode(), _ => !IsProcessing);
            DecodeCommand = new RelayCommand(_ => Decode(), _ => !IsProcessing);
            DetectGPUCommand = new RelayCommand(_ => DetectGPU());
            ClearLogCommand = new RelayCommand(_ =>
            {
                Log.Clear();
                LogText = "";
            });

            DetectGPU();
            EnsureFFmpeg();
        }

        private void EnsureFFmpeg()
        {
            bool ok = FFmpegRunner.EnsureFFmpeg(batPath =>
            {
                AddLog($"[警告] 未检测到 ffmpeg，已生成脚本: {batPath}");
                AddLog("请运行 install_ffmpeg.bat 安装并将 bin 目录加入 PATH 后重启程序。");
            });
            if (ok) AddLog("[FFmpeg] 已检测到 ffmpeg / ffprobe");
        }

        private void DetectGPU()
        {
            Task.Run(() =>
            {
                var info = GPUDetector.Detect();
                _gpu = info;
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    GPUStatus = info.Summary;
                    AddLog($"[GPU] {info.Summary}");
                });
            });
        }

        private void BrowseVideo()
        {
            var dlg = new OpenFileDialog
            {
                Filter = "视频/vmeta|*.mp4;*.mkv;*.avi;*.mov;*.flv;*.vmeta|所有文件|*.*",
                Title = "选择输入文件"
            };
            if (dlg.ShowDialog() == true)
            {
                InputPath = dlg.FileName;
                if (string.IsNullOrEmpty(OutputPath) && InputPath.EndsWith(".vmeta", StringComparison.OrdinalIgnoreCase))
                    OutputPath = Path.ChangeExtension(InputPath, ".mp4");
                else if (string.IsNullOrEmpty(OutputPath))
                    OutputPath = Path.ChangeExtension(InputPath, ".vnum");
            }
        }

        private void BrowseOutput()
        {
            var dlg = new SaveFileDialog
            {
                Filter = "vnum 数字流|*.vnum|MP4 视频|*.mp4|所有文件|*.*",
                Title = "选择输出路径"
            };
            if (dlg.ShowDialog() == true)
                OutputPath = dlg.FileName;
        }

        private void BrowseAudio()
        {
            var dlg = new OpenFileDialog
            {
                Filter = "音频数字流|*_aud.vnum|所有文件|*.*",
                Title = "选择 _aud.vnum 文件（解码时使用）"
            };
            if (dlg.ShowDialog() == true)
                AudioInputPath = dlg.FileName;
        }

        // ============== 编码 ==============
        private void Encode()
        {
            if (string.IsNullOrWhiteSpace(InputPath) || !File.Exists(InputPath))
            {
                AddLog("[错误] 请选择有效输入视频");
                return;
            }
            if (!FFmpegRunner.Exists())
            {
                MessageBox.Show("未检测到 ffmpeg，请先运行 install_ffmpeg.bat。", "FFmpeg 缺失");
                return;
            }

            IsProcessing = true;
            _cts = new CancellationTokenSource();

            _runningTask = Task.Run(async () =>
            {
                try
                {
                    _encodeStartTime = DateTime.UtcNow;
                    AddLog($"[Encode] 探测视频: {InputPath}");
                    var info = VideoFrameExtractor.Probe(InputPath, line => AddLog(line));

                    if (info.Width <= 0 || info.Height <= 0)
                    {
                        AddLog($"[Encode 错误] ffprobe 返回无效尺寸: {info.Width}x{info.Height}");
                        Application.Current?.Dispatcher.Invoke(() =>
                        {
                            MessageBox.Show($"ffprobe 返回无效尺寸 {info.Width}x{info.Height}\n请检查 ffmpeg 版本和视频文件。",
                                "探测失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                        });
                        return;
                    }

                    if (_gpu != null)
                    {
                        info.HasNVENC = _gpu.HasNVENC;
                        info.HasCUDA = _gpu.HasCUDA;
                        info.HasQSV = _gpu.HasQSV;
                        info.Encoder = UseNVENC ? _gpu.PreferredEncoder : "libx264";
                    }
                    AddLog($"[Encode] {info.Width}x{info.Height} @ {info.Fps:F3} fps, {info.FrameCount} 帧, codec={info.Codec}");
                    AddLog($"[Encode] 每帧数字流大小: {FormatBytes((long)info.Width * info.Height * 9)}");
                    if (info.HasAudio)
                    {
                        AddLog($"[Encode] 音频: {info.SampleRate}Hz {info.Channels}ch, {info.AudioCodec}, 采样数: {info.SampleCount}");
                        AddLog($"[Encode] 音频数字流大小: {FormatBytes((long)info.SampleCount * info.Channels * 5)}");
                    }

                    string vnumPath = OutputPath;
                    string vmetaPath = Path.ChangeExtension(vnumPath, ".vmeta");
                    string progressPath = vnumPath + ".progress";

                    int skipFrames = StreamOptimizer.ReadProgress(progressPath);
                    if (skipFrames > 0)
                        AddLog($"[Encode] 断点续传：已编码 {skipFrames} 帧，从第 {skipFrames + 1} 帧继续");

                    VMetaFile.Write(vmetaPath, info, UseRLE);
                    AddLog($"[Encode] 元数据写入: {vmetaPath}");

                    var frameChannel = Channel.CreateBounded<FrameData>(
                        new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.Wait });
                    var encChannel = Channel.CreateBounded<EncodedFrame>(
                        new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.Wait });

                    string hwaccel = "none";
                    AddLog($"[Encode] 抽帧模式：软件解码");
                    AddLog($"[Encode] 编码器：{info.Encoder}");

                    // 帧预览节流：每秒约 2 次
                    int previewInterval = info.Fps > 0
                        ? Math.Max(1, (int)Math.Round(info.Fps / 2))
                        : 5;
                    int lastPreviewFrame = -previewInterval;

                    var progressReporter = new Progress<(int frame, long bytes, double fps)>(p =>
                    {
                        UpdateEncodeProgress(p.frame, p.bytes, p.fps, info);
                        StreamOptimizer.WriteProgress(progressPath, p.frame);
                    });

                    var extractorTask = VideoFrameExtractor.ExtractToChannelAsync(
                        InputPath, info, frameChannel, hwaccel, skipFrames,
                        line => { if (!string.IsNullOrWhiteSpace(line)) AddLog("[ffmpeg-ext] " + line); },
                        _cts.Token);

                    var encoder = new ChannelEncoder(UseRLE);
                    var encoderTask = Task.Run(async () =>
                    {
                        try
                        {
                            await foreach (var f in frameChannel.Reader.ReadAllAsync(_cts.Token))
                            {
                                // 帧预览
                                if (f.Index - lastPreviewFrame >= previewInterval || f.Index < 3)
                                {
                                    lastPreviewFrame = f.Index;
                                    UpdatePreviewThumbnail(f);
                                }
                                var enc = encoder.EncodeFrame(f);
                                await encChannel.Writer.WriteAsync(enc, _cts.Token);
                            }
                        }
                        catch (OperationCanceledException) { }
                        finally { encChannel.Writer.TryComplete(); }
                    });

                    var progress = new NumericStreamWriter.Progress { FrameIndex = skipFrames };
                    var writerTask = NumericStreamWriter.WriteAsync(vnumPath, encChannel,
                        progress, progressReporter, false, info.Width, info.Height, _cts.Token);

                    Task audioTask = Task.CompletedTask;
                    if (info.HasAudio)
                    {
                        var audioSampleChannel = Channel.CreateBounded<AudioSampleData>(
                            new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.Wait });
                        var audioEncChannel = Channel.CreateBounded<EncodedAudioBlock>(
                            new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.Wait });

                        AddLog($"[Encode] 启动音频提取: {info.SampleRate}Hz {info.Channels}ch");

                        var audioExtractorTask = AudioFrameExtractor.ExtractToChannelAsync(
                            InputPath, info, audioSampleChannel, 0,
                            line => { if (!string.IsNullOrWhiteSpace(line)) AddLog("[ffmpeg-audio] " + line); },
                            _cts.Token);

                        var audioEncoder = new AudioChannelEncoder();
                        var audioEncoderTask = audioEncoder.RunAsync(audioSampleChannel, audioEncChannel, _cts.Token);

                        var audioProgressReporter = new Progress<(long samples, long bytes, double rate)>(p =>
                        {
                            AddLog($"[音频] 采样: {p.samples} / {info.SampleCount}, 大小: {FormatBytes(p.bytes)}, 速率: {p.rate:F0} samples/s");
                        });

                        var audioWriterTask = NumericStreamWriter.WriteAudioAsync(
                            vnumPath, audioEncChannel, 0, audioProgressReporter, _cts.Token);

                        audioTask = Task.WhenAll(audioExtractorTask, audioEncoderTask, audioWriterTask);
                    }

                    await Task.WhenAll(extractorTask, encoderTask, writerTask, audioTask);

                    // 检查输出
                    long vnumSize = 0;
                    try
                    {
                        if (File.Exists(vnumPath))
                            vnumSize = new FileInfo(vnumPath).Length;
                    }
                    catch { }

                    if (vnumSize == 0)
                    {
                        AddLog($"[Encode 错误] 输出文件 0 字节！");
                        Application.Current?.Dispatcher.Invoke(() =>
                        {
                            MessageBox.Show("编码完成但输出文件 0 字节！\n请查看日志中的 [ffmpeg-ext] 错误信息。",
                                "编码失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                        });
                    }
                    else
                    {
                        AddLog($"[Encode] 编码完成，输出大小: {FormatBytes(vnumSize)}");
                        try { File.Delete(progressPath); } catch { }
                        AddLog($"[Encode] 输出: {vnumPath}");

                        if (info.HasAudio)
                        {
                            string audPath = Path.Combine(
                                Path.GetDirectoryName(vnumPath) ?? ".",
                                Path.GetFileNameWithoutExtension(vnumPath) + "_aud.vnum");
                            try
                            {
                                long audSize = File.Exists(audPath) ? new FileInfo(audPath).Length : 0;
                                AddLog($"[Encode] 音频通道: {audPath} ({FormatBytes(audSize)})");
                                if (audSize == 0)
                                    AddLog($"[Encode 警告] 音频文件为 0 字节！音频提取可能失败");
                            }
                            catch { }
                        }

                        Application.Current?.Dispatcher.Invoke(() =>
                        {
                            MessageBox.Show($"编码完成！\nvnum: {vnumPath}\n大小: {FormatBytes(vnumSize)}\nvmeta: {vmetaPath}", "Encode");
                        });
                    }
                }
                catch (Exception ex)
                {
                    AddLog($"[Encode 错误] {ex.Message}");
                    Application.Current?.Dispatcher.Invoke(() =>
                    {
                        MessageBox.Show("编码失败: " + ex.Message, "错误");
                    });
                }
                finally
                {
                    Application.Current?.Dispatcher.Invoke(() => { IsProcessing = false; });
                }
            }, _cts.Token);
        }

        private void UpdateEncodeProgress(int frame, long bytes, double fps, VideoInfo info)
        {
            double videoFps = info.Fps > 0 ? info.Fps : 1;
            double speed = fps / videoFps;
            double pct = info.FrameCount > 0 ? Math.Min(100.0, frame * 100.0 / info.FrameCount) : 0;
            double elapsedSec = (DateTime.UtcNow - _encodeStartTime).TotalSeconds;

            double etaSec = 0;
            if (fps > 0 && info.FrameCount > 0)
                etaSec = Math.Max(0, (info.FrameCount - frame) / fps);

            long bps = elapsedSec > 1 ? (long)(bytes / elapsedSec) : 0;

            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                ProgressText = $"{frame} / {(info.FrameCount > 0 ? info.FrameCount.ToString() : "?")}";
                ProgressValue = pct;
                FpsText = $"{fps:F1}";
                SpeedText = $"{speed:F2}x";
                EtaText = FormatEta(etaSec);
                BytesPerSecText = $"{FormatBytes(bps)}/s";
                TotalBytesText = FormatBytes(bytes);
            }));
        }

        private void UpdatePreviewThumbnail(FrameData frame)
        {
            try
            {
                if (frame?.Rgb == null || frame.Rgb.Length == 0) return;
                int origW = frame.Width, origH = frame.Height;
                if (origW <= 0 || origH <= 0 || frame.Rgb.Length < origW * origH * 3) return;

                int thumbW = Math.Min(320, origW);
                int thumbH = Math.Max(1, (int)(origH * (double)thumbW / origW));
                byte[] thumbRgb = new byte[thumbW * thumbH * 3];

                for (int y = 0; y < thumbH; y++)
                {
                    int srcY = Math.Min(y * origH / thumbH, origH - 1);
                    for (int x = 0; x < thumbW; x++)
                    {
                        int srcX = Math.Min(x * origW / thumbW, origW - 1);
                        int srcIdx = (srcY * origW + srcX) * 3;
                        int dstIdx = (y * thumbW + x) * 3;
                        if (srcIdx + 2 < frame.Rgb.Length && dstIdx + 2 < thumbRgb.Length)
                        {
                            thumbRgb[dstIdx] = frame.Rgb[srcIdx];
                            thumbRgb[dstIdx + 1] = frame.Rgb[srcIdx + 1];
                            thumbRgb[dstIdx + 2] = frame.Rgb[srcIdx + 2];
                        }
                    }
                }

                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null) return;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        var bmp = BitmapSource.Create(thumbW, thumbH, 96, 96,
                            PixelFormats.Rgb24, null, thumbRgb, thumbW * 3);
                        bmp.Freeze();
                        PreviewImage = bmp;
                    }
                    catch { }
                }));
            }
            catch { }
        }

        // ============== 解码 ==============
        private async void Decode()
        {
            if (string.IsNullOrWhiteSpace(InputPath) || !File.Exists(InputPath))
            {
                AddLog("[错误] 请选择 .vmeta 文件作为输入");
                return;
            }

            string vmetaPath = InputPath;
            string vnumPath = Path.ChangeExtension(vmetaPath, ".vnum");
            if (!vmetaPath.EndsWith(".vmeta", StringComparison.OrdinalIgnoreCase))
            {
                AddLog("[提示] 输入文件不是 .vmeta，将自动推断路径");
                vmetaPath = Path.ChangeExtension(InputPath, ".vmeta");
                vnumPath = Path.ChangeExtension(vmetaPath, ".vnum");
            }

            if (!File.Exists(vmetaPath))
            {
                AddLog($"[错误] 找不到 vmeta: {vmetaPath}");
                return;
            }
            if (!File.Exists(vnumPath))
            {
                AddLog($"[错误] 找不到 vnum: {vnumPath}");
                return;
            }

            if (!FFmpegRunner.Exists())
            {
                MessageBox.Show("未检测到 ffmpeg，请先运行 install_ffmpeg.bat。", "FFmpeg 缺失");
                return;
            }

            IsProcessing = true;
            _cts = new CancellationTokenSource();
            try
            {
                AddLog($"[Decode] 读取元数据: {vmetaPath}");
                var info = VMetaFile.Read(vmetaPath);
                AddLog($"[Decode] {info.Width}x{info.Height} @ {info.Fps:F3} fps, {info.FrameCount} 帧, encoder={info.Encoder}");
                if (info.HasAudio)
                {
                    AddLog($"[Decode] 音频: {info.SampleRate}Hz {info.Channels}ch, codec={info.AudioCodec}, 采样数: {info.SampleCount}");
                }

                if (string.IsNullOrEmpty(OutputPath) || !(OutputPath.EndsWith(".mp4") || OutputPath.EndsWith(".mkv") || OutputPath.EndsWith(".avi")))
                    OutputPath = Path.ChangeExtension(vmetaPath, ".mp4");

                var encChannel = Channel.CreateBounded<EncodedFrame>(
                    new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.Wait });
                var decChannel = Channel.CreateBounded<DecodedFrame>(
                    new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.Wait });

                var reader = new NumericStreamReader(info);
                var readerTask = reader.ReadToChannelAsync(vnumPath, encChannel,
                    new Progress<(int frame, long total, double fps)>(p =>
                    {
                        Application.Current?.Dispatcher.Invoke(() =>
                        {
                            ProgressText = $"{p.frame} / {(info.FrameCount > 0 ? info.FrameCount.ToString() : "?")}";
                            ProgressValue = info.FrameCount > 0
                                ? Math.Min(100, p.frame * 100.0 / info.FrameCount)
                                : 0;
                            FpsText = $"{p.fps:F2}";
                            SpeedText = $"{p.fps / Math.Max(1, info.Fps):F2}x";
                        });
                    }), _cts.Token);

                var decoder = new ChannelDecoder(info.Width, info.Height);
                var decoderTask = decoder.RunAsync(encChannel, decChannel, _cts.Token);

                var writerTask = Task.Run(async () =>
                {
                    Stream stdin = null;
                    Process p = null;
                    try
                    {
                        p = FFmpegRunner.StartBuildVideoFromStream(
                            OutputPath, info.Width, info.Height, info.FpsNum, info.FpsDen,
                            info.Encoder, out stdin, line => AddLog("[ffmpeg-video] " + line));

                        int written = 0;
                        await foreach (var f in decChannel.Reader.ReadAllAsync(_cts.Token))
                        {
                            await stdin.WriteAsync(new ReadOnlyMemory<byte>(f.Rgb, 0, f.Rgb.Length), _cts.Token);
                            written++;
                            if (written % 50 == 0 || written < 5)
                                AddLog($"[Decode] 已写入 {written} 帧 到 ffmpeg stdin");
                        }
                        try { stdin.Flush(); } catch { }
                        stdin.Close();
                        p.WaitForExit(120000);
                        AddLog($"[Decode] 视频完成，写入 {written} 帧");
                    }
                    catch (Exception ex)
                    {
                        AddLog($"[Decode 视频写入错误] {ex.Message}");
                        try { p?.Kill(); } catch { }
                    }
                });

                Task audioDecodeTask = Task.CompletedTask;
                string tempAudioPath = null;
                if (info.HasAudio)
                {
                    string audioVnumPath = !string.IsNullOrWhiteSpace(AudioInputPath) && File.Exists(AudioInputPath)
                        ? AudioInputPath
                        : Path.Combine(Path.GetDirectoryName(vmetaPath) ?? ".",
                            Path.GetFileNameWithoutExtension(vmetaPath) + "_aud.vnum");

                    AddLog($"[音频解码] 查找: {audioVnumPath}");

                    if (!File.Exists(audioVnumPath))
                    {
                        AddLog($"[音频] _aud.vnum 不存在，跳过音频解码。可手动选择音频文件。");
                        goto skipAudio;
                    }

                    long audSize = new FileInfo(audioVnumPath).Length;
                    AddLog($"[音频解码] 读取: {audioVnumPath} ({FormatBytes(audSize)})");
                    if (audSize == 0)
                    {
                        AddLog($"[音频] _aud.vnum 为 0 字节，跳过音频解码");
                        goto skipAudio;
                    }

                    var audioEncChannel = Channel.CreateBounded<EncodedAudioBlock>(
                        new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.Wait });
                    var audioDecChannel = Channel.CreateBounded<DecodedAudioBlock>(
                        new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.Wait });

                    var audioReader = new NumericStreamAudioReader(info);
                    var audioReaderTask = audioReader.ReadToChannelAsync(audioVnumPath, audioEncChannel,
                        new Progress<(long samples, long total, double rate)>(p =>
                        {
                            AddLog($"[音频解码] 采样: {p.samples} / {p.total}, 速率: {p.rate:F0} samples/s");
                        }), _cts.Token);

                    var audioDecoder = new AudioChannelDecoder();
                    var audioDecoderTask = audioDecoder.RunAsync(audioEncChannel, audioDecChannel,
                        info.Channels, info.SampleRate, _cts.Token);

                    tempAudioPath = Path.Combine(
                        Path.GetDirectoryName(OutputPath) ?? ".",
                        Path.GetFileNameWithoutExtension(OutputPath) + "_temp_audio.aac");

                    var audioWriterTask = Task.Run(async () =>
                    {
                        Stream stdin = null;
                        Process p = null;
                        try
                        {
                            AddLog($"[音频解码] 编码 AAC: {info.SampleRate}Hz {info.Channels}ch → {tempAudioPath}");
                            p = FFmpegRunner.StartBuildAudioFromStream(
                                tempAudioPath, info.SampleRate, info.Channels,
                                "aac", out stdin, line => AddLog("[ffmpeg-audio] " + line));

                            long samplesWritten = 0;
                            await foreach (var block in audioDecChannel.Reader.ReadAllAsync(_cts.Token))
                            {
                                await stdin.WriteAsync(new ReadOnlyMemory<byte>(block.Pcm, 0, block.Pcm.Length), _cts.Token);
                                samplesWritten += block.SampleCount;
                            }
                            try { stdin.Flush(); } catch { }
                            stdin.Close();
                            p.WaitForExit(60000);
                            AddLog($"[音频解码] 完成，写入 {samplesWritten} 采样 → {tempAudioPath}");
                        }
                        catch (Exception ex)
                        {
                            AddLog($"[音频解码写入错误] {ex.Message}");
                            try { p?.Kill(); } catch { }
                        }
                    });

                    audioDecodeTask = Task.WhenAll(audioReaderTask, audioDecoderTask, audioWriterTask);
                }
                skipAudio:

                await Task.WhenAll(readerTask, decoderTask, writerTask, audioDecodeTask);

                if (info.HasAudio && tempAudioPath != null && File.Exists(tempAudioPath) && new FileInfo(tempAudioPath).Length > 0)
                {
                    AddLog($"[Decode] 合并视频+音频: {OutputPath} + {tempAudioPath}");
                    string mergedOutput = Path.Combine(
                        Path.GetDirectoryName(OutputPath) ?? ".",
                        Path.GetFileNameWithoutExtension(OutputPath) + "_merged.mp4");

                    await Task.Run(() =>
                    {
                        FFmpegRunner.MergeVideoAudio(OutputPath, tempAudioPath, mergedOutput,
                            line => AddLog("[ffmpeg-merge] " + line));
                    });

                    if (File.Exists(mergedOutput) && new FileInfo(mergedOutput).Length > 0)
                    {
                        AddLog($"[Decode] 合并完成: {OutputPath}");
                    }
                    else
                    {
                        AddLog($"[Decode 警告] 合并失败，视频不含音频");
                    }
                }
                else if (info.HasAudio)
                {
                    AddLog($"[Decode 警告] 音频解码未产生有效输出，视频不含音频");
                }

                AddLog($"[Decode] 输出: {OutputPath}");
                MessageBox.Show("解码完成！\n输出视频: " + OutputPath, "Decode");
            }
            catch (Exception ex)
            {
                AddLog($"[Decode 错误] {ex.Message}");
                MessageBox.Show("解码失败: " + ex.Message, "错误");
            }
            finally
            {
                IsProcessing = false;
            }
        }

        public void Cancel()
        {
            _cts?.Cancel();
            AddLog("[用户] 已请求取消");
        }

        private void AddLog(string line)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    string entry = $"[{DateTime.Now:HH:mm:ss}] {line}";
                    Log.Add(entry);
                    if (Log.Count > 500) Log.RemoveAt(0);
                    // 重建 LogText 用于 TextBox 显示
                    var sb = new StringBuilder();
                    foreach (var l in Log) sb.AppendLine(l);
                    LogText = sb.ToString();
                }
                catch { }
            }));
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class RelayCommand : System.Windows.Input.ICommand
    {
        private readonly Action<object> _execute;
        private readonly Predicate<object> _canExecute;

        public RelayCommand(Action<object> execute, Predicate<object> canExecute = null)
        {
            _execute = execute;
            _canExecute = canExecute;
        }

        public bool CanExecute(object parameter) => _canExecute?.Invoke(parameter) ?? true;
        public void Execute(object parameter) => _execute?.Invoke(parameter);
        public event EventHandler CanExecuteChanged
        {
            add { CommandManager.RequerySuggested += value; }
            remove { CommandManager.RequerySuggested -= value; }
        }
    }
}
