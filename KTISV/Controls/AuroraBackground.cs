using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering.Composition;
using KTISV.Services;

namespace KTISV.Controls
{
    /// <summary>
    /// 緩慢流動的極光背景。
    ///
    /// 動畫跑在渲染執行緒上,UI 執行緒忙的時候也不會停頓。光暈移動得很慢,
    /// 每秒 15 格就看不出差別,所以刻意不跑滿更新率 —— 省下來的留給音訊。
    /// 視窗最小化、切到別的程式或關掉動態效果時完全不重畫。
    /// </summary>
    public sealed class AuroraBackground : Control
    {
        public static readonly StyledProperty<bool> IsAnimatedProperty =
            AvaloniaProperty.Register<AuroraBackground, bool>(nameof(IsAnimated), true);

        public bool IsAnimated { get => GetValue(IsAnimatedProperty); set => SetValue(IsAnimatedProperty, value); }

        private CompositionCustomVisual? _visual;

        public AuroraBackground() => IsHitTestVisible = false;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (ElementComposition.GetElementVisual(this)?.Compositor is not { } compositor) return;
            _visual = compositor.CreateCustomVisual(new Handler());
            ElementComposition.SetElementChildVisual(this, _visual);
            _visual.Size = new Vector(Bounds.Width, Bounds.Height);
            AppTheme.Changed += Push;
            Push();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            AppTheme.Changed -= Push;
            _visual?.SendHandlerMessage(new State(false, []));
            ElementComposition.SetElementChildVisual(this, null);
            _visual = null;
            base.OnDetachedFromVisualTree(e);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == BoundsProperty && _visual is not null)
                _visual.Size = new Vector(Bounds.Width, Bounds.Height);
            else if (change.Property == IsAnimatedProperty)
                Push();
        }

        private void Push() => _visual?.SendHandlerMessage(new State(IsAnimated, AppTheme.Aurora));

        private sealed record State(bool Animated, Color[] Colors);

        /// <summary>一團光:中心與半徑以視窗大小為單位,沿橢圓軌道慢慢繞。</summary>
        private readonly record struct Blob(double X, double Y, double Radius,
                                            double SwingX, double SwingY, double Seconds, double Phase);

        private sealed class Handler : CompositionCustomVisualHandler
        {
            private static readonly TimeSpan FrameGap = TimeSpan.FromMilliseconds(1000.0 / 15 - 4);

            private static readonly TimeSpan LongestStep = TimeSpan.FromMilliseconds(200);

            private static readonly Blob[] Blobs =
            [
                new(0.14, 0.12, 0.55, 0.10, 0.12, 38, 0.0),
                new(0.86, 0.20, 0.50, 0.09, 0.14, 46, 1.7),
                new(0.68, 0.95, 0.60, 0.14, 0.09, 54, 3.1),
                new(0.22, 0.90, 0.42, 0.11, 0.10, 42, 4.6),
            ];

            private IImmutableBrush[] _brushes = [];
            private bool _animated;
            private bool _scheduled;
            private TimeSpan _drawn;
            private TimeSpan _flow;         // 光暈走了多久。停下來的時間不算,恢復時才不會跳位置

            public override void OnMessage(object message)
            {
                if (message is not State state) return;
                _animated = state.Animated && state.Colors.Length > 0;
                _brushes = Array.ConvertAll(state.Colors, color => (IImmutableBrush)
                    new ImmutableRadialGradientBrush(
                    [
                        new ImmutableGradientStop(0, color),
                        new ImmutableGradientStop(0.5, Color.FromArgb((byte)(color.A * 0.38), color.R, color.G, color.B)),
                        new ImmutableGradientStop(1, Color.FromArgb(0, color.R, color.G, color.B)),
                    ], radiusX: RelativeScalar.Middle, radiusY: RelativeScalar.Middle));
                Invalidate();
                Schedule();
            }

            private void Schedule()
            {
                if (!_animated || _scheduled) return;
                _scheduled = true;
                RegisterForNextAnimationFrameUpdate();
            }

            public override void OnAnimationFrameUpdate()
            {
                _scheduled = false;
                var gap = CompositionNow - _drawn;
                if (gap >= FrameGap)
                {
                    _drawn = CompositionNow;
                    _flow += gap < LongestStep ? gap : LongestStep;
                    Invalidate();
                }
                Schedule();
            }

            public override void OnRender(ImmediateDrawingContext context)
            {
                var (width, height) = (EffectiveSize.X, EffectiveSize.Y);
                if (width <= 0 || height <= 0) return;
                var now = _flow.TotalSeconds;
                var size = Math.Max(width, height);
                using var _ = context.PushClip(new Rect(0, 0, width, height));
                for (var i = 0; i < Blobs.Length && i < _brushes.Length; i++)
                {
                    var b = Blobs[i];
                    var angle = now / b.Seconds * Math.Tau + b.Phase;
                    var center = new Point((b.X + Math.Cos(angle) * b.SwingX) * width,
                                           (b.Y + Math.Sin(angle * 0.8) * b.SwingY) * height);
                    var radius = b.Radius * size * (1 + 0.08 * Math.Sin(angle * 1.3));
                    context.DrawEllipse(_brushes[i], null, center, radius, radius);
                }
            }
        }
    }
}
