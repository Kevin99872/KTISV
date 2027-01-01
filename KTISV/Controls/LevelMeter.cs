using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using KTISV.Services;

namespace KTISV.Controls
{
    /// <summary>
    /// 水平電平表:RMS 實心條 + 峰值保持線 + 削波指示。
    /// 刻度為 dBFS,以 -60 dB 為底、0 dB 為滿格,並在 -18 / -6 dB 畫刻度線。
    /// </summary>
    public sealed class LevelMeter : Control
    {
        public static readonly StyledProperty<double> RmsDbProperty =
            AvaloniaProperty.Register<LevelMeter, double>(nameof(RmsDb), -72.0);

        public static readonly StyledProperty<double> PeakDbProperty =
            AvaloniaProperty.Register<LevelMeter, double>(nameof(PeakDb), -72.0);

        public static readonly StyledProperty<double> HoldDbProperty =
            AvaloniaProperty.Register<LevelMeter, double>(nameof(HoldDb), -72.0);

        public static readonly StyledProperty<bool> IsClippingProperty =
            AvaloniaProperty.Register<LevelMeter, bool>(nameof(IsClipping));

        public double RmsDb { get => GetValue(RmsDbProperty); set => SetValue(RmsDbProperty, value); }
        public double PeakDb { get => GetValue(PeakDbProperty); set => SetValue(PeakDbProperty, value); }
        public double HoldDb { get => GetValue(HoldDbProperty); set => SetValue(HoldDbProperty, value); }
        public bool IsClipping { get => GetValue(IsClippingProperty); set => SetValue(IsClippingProperty, value); }

        private const double FloorDb = -60.0;
        private const double CeilingDb = 0.0;

        private static IBrush TrackBrush => AppTheme.Controls.Track;
        // 電平表每秒重畫二十幾次,畫筆依調色盤快取,換佈景才重建
        private static ControlPalette? _tickPalette;
        private static IPen? _tickPen;
        private static IPen TickPen
        {
            get
            {
                var palette = AppTheme.Controls;
                if (_tickPen is null || !ReferenceEquals(_tickPalette, palette))
                {
                    var ink = palette.Ink;
                    _tickPen = new Pen(new SolidColorBrush(Color.FromArgb(0x60, ink.R, ink.G, ink.B)), 1);
                    _tickPalette = palette;
                }
                return _tickPen;
            }
        }
        private static readonly double[] Ticks = [-18.0, -6.0];
        private static IBrush PeakBrush => AppTheme.Controls.Strong;
        private static readonly IBrush ClipBrush = new SolidColorBrush(Color.FromRgb(0xff, 0x45, 0x3a));
        private static IBrush ClipIdleBrush => AppTheme.Controls.Idle;

        private static readonly LinearGradientBrush BarBrush = new()
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(0x2e, 0xcc, 0x71), 0.00),
                new GradientStop(Color.FromRgb(0x2e, 0xcc, 0x71), 0.62),
                new GradientStop(Color.FromRgb(0xf1, 0xc4, 0x0f), 0.82),
                new GradientStop(Color.FromRgb(0xff, 0x6b, 0x35), 0.94),
                new GradientStop(Color.FromRgb(0xff, 0x45, 0x3a), 1.00),
            },
        };

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            AppTheme.Changed += InvalidateVisual;
            InvalidateVisual();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            AppTheme.Changed -= InvalidateVisual;
            base.OnDetachedFromVisualTree(e);
        }

        static LevelMeter()
        {
            AffectsRender<LevelMeter>(IsClippingProperty);
        }

        // 電平每秒只送來二十幾次;畫面上的長度每一格往目標靠近,看起來才是連續的
        private double _shownRms = -72;
        private double _shownHold = -72;
        private TimeSpan? _lastFrame;
        private bool _framePending;

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == RmsDbProperty || change.Property == HoldDbProperty) RequestFrame();
        }

        private void RequestFrame()
        {
            if (_framePending) return;
            if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not { } top)
            {
                (_shownRms, _shownHold, _lastFrame) = (RmsDb, HoldDb, null);
                InvalidateVisual();
                return;
            }
            _framePending = true;
            top.RequestAnimationFrame(OnFrame);
        }

        private void OnFrame(TimeSpan now)
        {
            _framePending = false;
            var step = _lastFrame is { } last ? Math.Min(0.1, (now - last).TotalSeconds) : 1.0 / 60;
            _shownRms = Approach(_shownRms, RmsDb, step);
            _shownHold = Approach(_shownHold, HoldDb, step);
            InvalidateVisual();
            if (_shownRms == RmsDb && _shownHold == HoldDb) _lastFrame = null;
            else { _lastFrame = now; RequestFrame(); }
        }

        /// <summary>上升快、下降慢一點,和實體電平表的手感一致。</summary>
        private static double Approach(double from, double to, double seconds)
        {
            if (!double.IsFinite(to) || !double.IsFinite(from)) return to;
            var next = to + (from - to) * Math.Exp(-seconds / (to > from ? 0.02 : 0.06));
            return Math.Abs(next - to) < 0.1 ? to : next;
        }

        protected override Size MeasureOverride(Size availableSize) => new(availableSize.Width, 14);

        public override void Render(DrawingContext context)
        {
            var bounds = Bounds;
            if (bounds.Width <= 1 || bounds.Height <= 0) return;

            const double clipWidth = 8.0;
            const double gap = 3.0;
            var trackWidth = Math.Max(0, bounds.Width - clipWidth - gap);
            var track = new Rect(0, 0, trackWidth, bounds.Height);

            context.DrawRectangle(TrackBrush, null, track, 2, 2);

            var rms = Normalize(_shownRms);
            if (rms > 0)
            {
                var barRect = new Rect(0, 0, trackWidth * rms, bounds.Height);
                // 漸層要對整條軌道取色,否則短音量條也會出現紅色
                using (context.PushClip(barRect))
                    context.DrawRectangle(BarBrush, null, track, 2, 2);
            }

            foreach (var tick in Ticks)
            {
                var x = Math.Round(trackWidth * Normalize(tick)) + 0.5;
                context.DrawLine(TickPen,
                                 new Point(x, 1), new Point(x, bounds.Height - 1));
            }

            var hold = Normalize(_shownHold);
            if (hold > 0.001)
            {
                var x = Math.Min(trackWidth - 1.5, trackWidth * hold);
                context.DrawRectangle(PeakBrush, null,
                                      new Rect(x, 0, 1.5, bounds.Height));
            }

            context.DrawRectangle(IsClipping ? ClipBrush : ClipIdleBrush, null,
                                  new Rect(trackWidth + gap, 0, clipWidth, bounds.Height), 2, 2);
        }

        private static double Normalize(double db)
        {
            if (double.IsNaN(db) || db <= FloorDb) return 0.0;
            if (db >= CeilingDb) return 1.0;
            return (db - FloorDb) / (CeilingDb - FloorDb);
        }
    }
}
