using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using KTISV.Services;

namespace KTISV.Controls
{
    /// <summary>
    /// 以音軌波形呈現的進度條:整首歌的峰值包絡,已播放的部分亮起。點擊或拖動即跳轉。
    /// 只有原曲時上下對稱;有人聲分軌時上半是原曲、下半是人聲 —— 疊在一起的話,
    /// 人聲為主的段落兩者幾乎一樣高,原曲會被整個蓋掉。
    /// 包絡由引擎在載入時算好(0–255),這裡只負責畫。
    /// </summary>
    public sealed class WaveformSeekBar : Control
    {
        public static readonly StyledProperty<double> ValueProperty =
            AvaloniaProperty.Register<WaveformSeekBar, double>(nameof(Value),
                defaultBindingMode: BindingMode.TwoWay);

        public static readonly StyledProperty<double> MaximumProperty =
            AvaloniaProperty.Register<WaveformSeekBar, double>(nameof(Maximum));

        public static readonly StyledProperty<IReadOnlyList<byte>?> PeaksProperty =
            AvaloniaProperty.Register<WaveformSeekBar, IReadOnlyList<byte>?>(nameof(Peaks));

        public static readonly StyledProperty<IReadOnlyList<byte>?> VocalPeaksProperty =
            AvaloniaProperty.Register<WaveformSeekBar, IReadOnlyList<byte>?>(nameof(VocalPeaks));

        public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
        public IReadOnlyList<byte>? Peaks { get => GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
        public IReadOnlyList<byte>? VocalPeaks { get => GetValue(VocalPeaksProperty); set => SetValue(VocalPeaksProperty, value); }

        private static IBrush BackgroundBrush => AppTheme.Controls.Surface;
        private static IBrush PlayedBrush => AppTheme.Controls.Accent;
        private static IBrush UnplayedBrush => AppTheme.Controls.Unplayed;
        private static IBrush VocalPlayedBrush => AppTheme.Controls.Vocal;
        private static IBrush VocalUnplayedBrush => AppTheme.Controls.VocalUnplayed;

        // 播放中與滑鼠移動時一直重畫,畫筆依調色盤快取,換佈景才重建
        private sealed record PenSet(ControlPalette Palette, IPen Center, IPen Playhead, IPen Hover);

        private static PenSet? _pens;

        private static PenSet Pens
        {
            get
            {
                var p = AppTheme.Controls;
                if (_pens is null || !ReferenceEquals(_pens.Palette, p))
                {
                    _pens = new PenSet(p,
                        new Pen(p.Idle, 1),
                        new Pen(p.Strong, 2),
                        new Pen(new SolidColorBrush(Color.FromArgb(0x80, p.Ink.R, p.Ink.G, p.Ink.B)), 1));
                }
                return _pens;
            }
        }

        private const double BarWidth = 2.0;
        private const double BarGap = 1.0;

        /// <summary>開始拖動(按下)。在第一次改變 <see cref="Value"/> 之前觸發。</summary>
        public event EventHandler? SeekStarted;

        /// <summary>結束拖動(放開或失去指標擷取)。</summary>
        public event EventHandler? SeekCompleted;

        private double? _hoverX;
        private bool _dragging;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            AppTheme.Changed += InvalidateVisual;
            _framePending = false;
            _lastFrame = _anchorTime = null;
            InvalidateVisual();
            RequestFrame();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            AppTheme.Changed -= InvalidateVisual;
            base.OnDetachedFromVisualTree(e);
        }

        public static readonly StyledProperty<bool> IsPlayingProperty =
            AvaloniaProperty.Register<WaveformSeekBar, bool>(nameof(IsPlaying));

        public bool IsPlaying { get => GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }

        // 引擎每秒只回報幾次位置;中間用螢幕每一格的時間往前推,播放頭才會連續移動
        private double _shownValue;
        private double _anchorValue;
        private TimeSpan? _anchorTime;
        private TimeSpan? _lastFrame;
        private bool _framePending;

        /// <summary>超過這麼久沒有新位置就停住,引擎卡住時播放頭不會自己往前跑。</summary>
        private const double LongestGuess = 0.5;

        private void RequestFrame()
        {
            if (_framePending || !IsPlaying || TopLevel.GetTopLevel(this) is not { } top) return;
            _framePending = true;
            top.RequestAnimationFrame(OnFrame);
        }

        private void OnFrame(TimeSpan now)
        {
            _framePending = false;
            if (!IsPlaying || _dragging) { _lastFrame = null; return; }
            var step = _lastFrame is { } last ? Math.Min(0.1, (now - last).TotalSeconds) : 0;
            _lastFrame = now;
            _anchorTime ??= now;
            var target = _anchorValue + Math.Min(LongestGuess, (now - _anchorTime.Value).TotalSeconds);
            var next = _shownValue + step;
            // 和引擎的差距慢慢補回來;跳轉(差很多)直接過去
            next = Math.Abs(target - next) > LongestGuess ? target : next + (target - next) * Math.Min(1, step * 6);
            _shownValue = next;
            InvalidateVisual();
            RequestFrame();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == ValueProperty)
            {
                _anchorValue = Value;
                _anchorTime = null;             // 下一格開始計時
                if (!IsPlaying || _dragging || Math.Abs(Value - _shownValue) > LongestGuess) _shownValue = Value;
                InvalidateVisual();
                RequestFrame();
            }
            else if (change.Property == IsPlayingProperty)
            {
                _shownValue = _anchorValue = Value;
                _anchorTime = _lastFrame = null;
                InvalidateVisual();
                RequestFrame();
            }
        }

        static WaveformSeekBar()
        {
            AffectsRender<WaveformSeekBar>(MaximumProperty,
                                           PeaksProperty, VocalPeaksProperty);
            FocusableProperty.OverrideDefaultValue<WaveformSeekBar>(false);
        }

        public WaveformSeekBar()
        {
            Cursor = new Cursor(StandardCursorType.Hand);
        }

        protected override Size MeasureOverride(Size availableSize)
            => new(double.IsInfinity(availableSize.Width) ? 200 : availableSize.Width, 40);

        public override void Render(DrawingContext context)
        {
            var w = Bounds.Width;
            var h = Bounds.Height;
            if (w <= 1 || h <= 1) return;

            context.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, w, h), 4, 4);
            var mid = Math.Round(h / 2) + 0.5;
            var half = h / 2 - 3;
            var progress = Maximum > 0 ? Math.Clamp(_shownValue / Maximum, 0, 1) : 0;
            var playX = progress * w;

            var peaks = Peaks;
            if (peaks is null || peaks.Count == 0)
            {
                // 還沒有波形(沒載入):退化成一條細軌道,仍可顯示進度
                context.DrawLine(Pens.Center, new Point(0, mid), new Point(w, mid));
                if (playX > 0)
                    context.DrawRectangle(PlayedBrush, null, new Rect(0, mid - 1.5, playX, 3), 1.5, 1.5);
            }
            else
            {
                var vocals = VocalPeaks is { Count: > 0 } v ? v : null;
                DrawBars(context, peaks, w, mid, half, playX, PlayedBrush, UnplayedBrush,
                         up: true, down: vocals is null);
                if (vocals is not null)
                    DrawBars(context, vocals, w, mid, half, playX, VocalPlayedBrush, VocalUnplayedBrush,
                             up: false, down: true);
            }

            if (_hoverX is { } hover && !_dragging)
                context.DrawLine(Pens.Hover, new Point(hover, 2), new Point(hover, h - 2));
            if (Maximum > 0)
            {
                var x = Math.Clamp(playX, 1, w - 1);
                context.DrawLine(Pens.Playhead, new Point(x, 1), new Point(x, h - 1));
            }
        }

        private static void DrawBars(DrawingContext context, IReadOnlyList<byte> peaks, double w,
                                     double mid, double half, double playX, IBrush played, IBrush unplayed,
                                     bool up, bool down)
        {
            var step = BarWidth + BarGap;
            var count = Math.Max(1, (int)(w / step));
            for (var i = 0; i < count; i++)
            {
                // 一根柱子可能涵蓋好幾格包絡:取其中最大值,才不會漏掉短促的峰
                var from = (int)((long)i * peaks.Count / count);
                var to = Math.Max(from + 1, (int)((long)(i + 1) * peaks.Count / count));
                byte peak = 0;
                for (var j = from; j < to && j < peaks.Count; j++)
                    if (peaks[j] > peak) peak = peaks[j];

                var x = i * step;
                var height = Math.Max(1.0, peak / 255.0 * half);
                var brush = x + BarWidth / 2 < playX ? played : unplayed;
                var top = up ? mid - height : mid + 0.5;
                var bottom = down ? mid + height : mid - 0.5;
                context.DrawRectangle(brush, null, new Rect(x, top, BarWidth, bottom - top));
            }
        }

        // ── 互動 ────────────────────────────────────────────────────────
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Maximum <= 0) return;
            _dragging = true;
            SeekStarted?.Invoke(this, EventArgs.Empty);
            e.Pointer.Capture(this);
            SeekTo(e.GetPosition(this).X);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var x = e.GetPosition(this).X;
            _hoverX = Math.Clamp(x, 0, Bounds.Width);
            if (_dragging) SeekTo(x);
            else InvalidateVisual();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (!_dragging) return;
            e.Pointer.Capture(null);   // 觸發 OnPointerCaptureLost → 結束拖動
            EndDrag();
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            EndDrag();
        }

        private void EndDrag()
        {
            if (!_dragging) return;
            _dragging = false;
            SeekCompleted?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            _hoverX = null;
            InvalidateVisual();
        }

        private void SeekTo(double x)
        {
            if (Bounds.Width <= 0 || Maximum <= 0) return;
            Value = Math.Clamp(x / Bounds.Width, 0, 1) * Maximum;
        }
    }
}
