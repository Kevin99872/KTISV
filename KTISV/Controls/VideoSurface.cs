using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace KTISV.Controls
{
    /// <summary>要播的畫面。聲音不在這裡 —— 一律由引擎播。</summary>
    public sealed record VideoSource(string Path, string Ffmpeg, int Width, int Height, double Fps);

    /// <summary>
    /// 跟著引擎播放位置走的影片畫面。
    ///
    /// 用 ffmpeg 解出原始影格、自己畫,不用內嵌瀏覽器:很多歌曲禁止嵌入播放,
    /// 而且瀏覽器是獨立視窗,會蓋在過場動畫與精靈上面,也沒辦法和分離後的聲音對時。
    ///
    /// 解碼在背景執行緒。佇列滿了就不再讀,ffmpeg 寫不進管線自然會停,
    /// 所以暫停時不耗 CPU。
    /// </summary>
    public sealed class VideoSurface : Control
    {
        public static readonly StyledProperty<VideoSource?> SourceProperty =
            AvaloniaProperty.Register<VideoSurface, VideoSource?>(nameof(Source));

        /// <summary>引擎回報的播放位置(秒)。每秒約五次,中間自己推算。</summary>
        public static readonly StyledProperty<double> PositionProperty =
            AvaloniaProperty.Register<VideoSurface, double>(nameof(Position));

        public static readonly StyledProperty<bool> IsPlayingProperty =
            AvaloniaProperty.Register<VideoSurface, bool>(nameof(IsPlaying));

        /// <summary>看不到的時候(切到別頁、最小化)設成 false,解碼會整個停掉。</summary>
        public static readonly StyledProperty<bool> IsActiveProperty =
            AvaloniaProperty.Register<VideoSurface, bool>(nameof(IsActive), true);

        public VideoSource? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
        public double Position { get => GetValue(PositionProperty); set => SetValue(PositionProperty, value); }
        public bool IsPlaying { get => GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }
        public bool IsActive { get => GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }

        private Decoder? _decoder;
        private WriteableBitmap? _frame;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Restart();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            StopDecoder();
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == SourceProperty)
            {
                _frame = null;
                Restart();
                InvalidateVisual();
            }
            else if (change.Property == IsActiveProperty) Restart();
            else if (change.Property == PositionProperty || change.Property == IsPlayingProperty)
                _decoder?.Sync(Position, IsPlaying);
        }

        private void Restart()
        {
            StopDecoder();
            if (!IsActive || !this.IsAttachedToVisualTree() || OperatingSystem.IsIOS()
                || Source is not { Width: > 0, Height: > 0 } source) return;
            _decoder = new Decoder(source, OnFrame);
            _decoder.Sync(Position, IsPlaying);
            _decoder.Start();
        }

        private void StopDecoder()
        {
            _decoder?.Dispose();
            _decoder = null;
        }

        private void OnFrame(Decoder sender, WriteableBitmap frame) => Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(sender, _decoder)) return;
            _frame = frame;
            InvalidateVisual();
        }, DispatcherPriority.Render);

        public override void Render(DrawingContext context)
        {
            if (_frame is not { } frame || Bounds.Width <= 0 || Bounds.Height <= 0) return;
            var scale = Math.Min(Bounds.Width / frame.Size.Width, Bounds.Height / frame.Size.Height);
            var size = frame.Size * scale;
            context.DrawImage(frame, new Rect(frame.Size),
                new Rect((Bounds.Width - size.Width) / 2, (Bounds.Height - size.Height) / 2,
                         size.Width, size.Height));
        }

        /// <summary>一個來源對應一個解碼器,換來源就整個丟掉重來。</summary>
        private sealed class Decoder : IDisposable
        {
            private const int QueueLimit = 6;
            private const double MaxFps = 30;

            private readonly VideoSource _source;
            private readonly Action<Decoder, WriteableBitmap> _show;
            private readonly int _width, _height, _bytes;
            private readonly double _fps;

            private readonly object _gate = new();
            private readonly Queue<(double Time, byte[] Data)> _ready = new();
            private readonly Stack<byte[]> _spare = new();
            private Process? _process;
            private int _generation;
            private bool _ended, _delivered;
            private double _startedAt;
            private volatile bool _stopped;

            // 時鐘:引擎回報的位置 + 之後經過的時間
            private double _anchor;
            private long _anchorTick = Stopwatch.GetTimestamp();
            private bool _playing;

            public Decoder(VideoSource source, Action<Decoder, WriteableBitmap> show)
            {
                _source = source;
                _show = show;
                // 畫面區寬度有限,超過 1280 只是白白搬記憶體。yuv420 要求偶數邊長。
                var scale = Math.Min(1.0, 1280.0 / source.Width);
                _width = Math.Max(2, (int)(source.Width * scale) / 2 * 2);
                _height = Math.Max(2, (int)(source.Height * scale) / 2 * 2);
                _bytes = _width * _height * 4;
                _fps = source.Fps is > 1 and <= MaxFps ? source.Fps : MaxFps;
            }

            public void Start() =>
                new Thread(Present) { IsBackground = true, Name = "ktisv-video" }.Start();

            private double Now => _playing
                ? _anchor + Stopwatch.GetElapsedTime(_anchorTick).TotalSeconds
                : _anchor;

            public void Sync(double position, bool playing)
            {
                lock (_gate)
                {
                    var drift = position - Now;
                    // 回報本身有幾十毫秒的抖動,直接套用畫面會一頓一頓;小誤差慢慢追
                    _anchor = playing && _playing && Math.Abs(drift) < 0.25
                        ? Now + drift * 0.15
                        : position;
                    _anchorTick = Stopwatch.GetTimestamp();
                    _playing = playing;
                    Monitor.PulseAll(_gate);
                }
            }

            private void Present()
            {
                // 輪流寫三張:正在顯示的、可能還在被渲染執行緒讀的,都不會被覆寫
                var bitmaps = new WriteableBitmap[3];
                var next = 0;
                var shown = double.NaN;
                try
                {
                    while (!_stopped)
                    {
                        byte[]? data = null;
                        lock (_gate)
                        {
                            var now = Now;
                            // 跳轉:往回,或落後太多追不上
                            var head = _ready.Count > 0 ? _ready.Peek().Time
                                : double.IsNaN(shown) ? _startedAt : shown;
                            // 第一張還沒出來時給 ffmpeg 久一點,否則慢的機器會一直重開
                            var patience = _delivered ? 2.0 : 10.0;
                            var lost = head > now + 1.0 || (!_ended && now > head + patience);
                            if (_process is null || lost)
                            {
                                Open(Math.Max(0, now));
                                shown = double.NaN;
                            }

                            // 暫停時也要顯示一張(剛載入、剛跳轉)
                            while (_ready.Count > 0 && (_ready.Peek().Time <= now || double.IsNaN(shown)))
                            {
                                if (data is not null) _spare.Push(data);    // 來不及顯示的直接略過
                                (shown, data) = _ready.Dequeue();
                            }
                            if (data is not null) Monitor.PulseAll(_gate);
                            else
                            {
                                var wait = _playing && _ready.Count > 0
                                    ? (int)Math.Clamp((_ready.Peek().Time - now) * 1000, 1, 50)
                                    : _playing ? 15 : 200;
                                Monitor.Wait(_gate, wait);
                                continue;
                            }
                        }

                        var bitmap = bitmaps[next] ??= new WriteableBitmap(
                            new PixelSize(_width, _height), new Vector(96, 96),
                            PixelFormat.Bgra8888, AlphaFormat.Opaque);
                        next = (next + 1) % bitmaps.Length;
                        using (var target = bitmap.Lock())
                            for (var y = 0; y < _height; y++)
                                System.Runtime.InteropServices.Marshal.Copy(
                                    data, y * _width * 4, target.Address + y * target.RowBytes, _width * 4);
                        lock (_gate) _spare.Push(data);
                        _show(this, bitmap);
                    }
                }
                catch (Exception ex)
                {
                    // 畫面壞掉不能拖垮正在唱的歌
                    Trace.WriteLine($"video: {ex.Message}");
                }
                finally
                {
                    lock (_gate) Close();
                }
            }

            /// <summary>從指定秒數開始解碼。呼叫端已持有鎖。</summary>
            private void Open(double position)
            {
                Close();
                _startedAt = position;
                _ended = _delivered = false;
                if (OperatingSystem.IsIOS()) return;
                var info = new ProcessStartInfo(_source.Ffmpeg)
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                foreach (var arg in new[]
                {
                    "-nostdin", "-hide_banner", "-loglevel", "quiet", "-threads", "2",
                    "-ss", position.ToString("0.###", CultureInfo.InvariantCulture),
                    "-i", _source.Path, "-an", "-sn",
                    "-vf", string.Create(CultureInfo.InvariantCulture, $"fps={_fps:0.###},scale={_width}:{_height}"),
                    "-pix_fmt", "bgra", "-f", "rawvideo", "-",
                }) info.ArgumentList.Add(arg);

                var process = Process.Start(info) ?? throw new IOException("ffmpeg");
                _process = process;
                var generation = ++_generation;
                new Thread(() => Read(process, generation, position))
                {
                    IsBackground = true, Name = "ktisv-video-read",
                }.Start();
            }

            private void Read(Process process, int generation, double start)
            {
                try
                {
                    var stream = process.StandardOutput.BaseStream;
                    for (var index = 0; ; index++)
                    {
                        byte[] buffer;
                        lock (_gate)
                        {
                            while (_ready.Count >= QueueLimit && generation == _generation && !_stopped)
                                Monitor.Wait(_gate);
                            if (generation != _generation || _stopped) return;
                            buffer = _spare.Count > 0 ? _spare.Pop() : new byte[_bytes];
                        }
                        stream.ReadExactly(buffer);
                        lock (_gate)
                        {
                            if (generation != _generation) return;
                            _delivered = true;
                            _ready.Enqueue((start + index / _fps, buffer));
                            Monitor.PulseAll(_gate);
                        }
                    }
                }
                catch (Exception)
                {
                    // 播到結尾,或行程被結束了
                    lock (_gate)
                        if (generation == _generation) _ended = true;
                }
            }

            private void Close()
            {
                _generation++;
                while (_ready.Count > 0) _spare.Push(_ready.Dequeue().Data);
                Monitor.PulseAll(_gate);
                if (_process is null) return;
                try
                {
                    if (!OperatingSystem.IsIOS()) _process.Kill();
                }
                catch (Exception)
                {
                    // 已經自己結束了
                }
                _process.Dispose();
                _process = null;
            }

            public void Dispose()
            {
                _stopped = true;
                lock (_gate) Monitor.PulseAll(_gate);
            }
        }
    }
}
