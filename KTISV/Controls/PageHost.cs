using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace KTISV.Controls
{
    /// <summary>
    /// 一次顯示一頁的容器。往後的頁從右邊滑入、往前的頁從左邊滑入,
    /// 方向永遠和順序一致。
    ///
    /// 過場只動透明度與位移,跑在渲染執行緒上,不會觸發版面重排。
    /// 頁面不會被移出視覺樹,所以捲動位置、輸入到一半的字都留著。
    /// </summary>
    public sealed class PageHost : Panel
    {
        public static readonly StyledProperty<int> SelectedIndexProperty =
            AvaloniaProperty.Register<PageHost, int>(nameof(SelectedIndex));

        /// <summary>滑動距離。大頁面用小一點的位移,看起來比較穩。</summary>
        public static readonly StyledProperty<double> TravelProperty =
            AvaloniaProperty.Register<PageHost, double>(nameof(Travel), 48);

        public static readonly StyledProperty<bool> IsAnimatedProperty =
            AvaloniaProperty.Register<PageHost, bool>(nameof(IsAnimated), true);

        public int SelectedIndex { get => GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }
        public double Travel { get => GetValue(TravelProperty); set => SetValue(TravelProperty, value); }
        public bool IsAnimated { get => GetValue(IsAnimatedProperty); set => SetValue(IsAnimatedProperty, value); }

        private static readonly TimeSpan EnterTime = TimeSpan.FromMilliseconds(320);
        private static readonly TimeSpan LeaveTime = TimeSpan.FromMilliseconds(140);

        /// <summary>看不見、但仍會真的繪製的透明度。設成 0 會被直接略過。</summary>
        private const float Faint = 0.004f;

        /// <summary>畫面上的那一頁;_target 是要換過去的那一頁,準備期間兩者不同。</summary>
        private int _shown = -1;
        private int _target = -1;
        private int _run;

        public PageHost() => ClipToBounds = true;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Show(SelectedIndex, animate: false);
            _ = WarmUpAsync();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == SelectedIndexProperty && _shown >= 0) Show(SelectedIndex, IsAnimated);
        }

        /// <summary>
        /// 趁閒置把還沒看過的頁面先排版並真的畫一次(幾乎透明,看不出來)。
        /// 樣板展開與第一次繪製是切頁最貴的部分,不先做的話每一頁第一次打開都會頓一下。
        /// </summary>
        private async Task WarmUpAsync()
        {
            await Task.Delay(600);
            for (var i = 0; i < Children.Count; i++)
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                if (!this.IsAttachedToVisualTree() || TopLevel.GetTopLevel(this) is not { } top) return;
                var page = Children[i];
                if (page.IsVisible) continue;
                page.IsHitTestVisible = false;
                page.IsVisible = true;
                Animate(page, Faint, Faint, 0, 0, TimeSpan.FromMilliseconds(1));

                var drawn = new TaskCompletionSource();
                top.RequestAnimationFrame(_ => top.RequestAnimationFrame(_ => drawn.TrySetResult()));
                await Task.WhenAny(drawn.Task, Task.Delay(500));      // 視窗縮小時不會有下一格
                if (i == _shown || i == _target) continue;            // 等待時使用者剛好切過來了
                page.IsVisible = false;
                page.IsHitTestVisible = true;
            }
        }

        private void Show(int index, bool animate)
        {
            if (Children.Count == 0) return;
            index = Math.Clamp(index, 0, Children.Count - 1);
            if (index == _target) return;
            _target = index;
            var run = ++_run;

            var page = Children[index];
            page.IsHitTestVisible = true;
            page.IsVisible = true;
            var top = TopLevel.GetTopLevel(this);
            if (!animate || _shown < 0 || top is null)
            {
                _shown = index;
                Animate(page, 1, 1, 0, 0, TimeSpan.FromMilliseconds(1));
                HideOthers();
                return;
            }
            if (index == _shown)
            {
                HideOthers();           // 還沒開始換頁就切回來了
                return;
            }

            // 新頁面的排版與第一次繪製最花時間。先讓它在幾乎透明的狀態下做完,
            // 兩格之後才開始動,掉格就不會發生在移動途中
            Children[_shown].IsHitTestVisible = false;
            Animate(page, Faint, Faint, 0, 0, TimeSpan.FromMilliseconds(1));
            top.RequestAnimationFrame(_ => top.RequestAnimationFrame(_ =>
            {
                if (run == _run) Slide(index);
            }));
        }

        private void Slide(int index)
        {
            var previous = _shown;
            _shown = index;
            if (previous >= Children.Count || index >= Children.Count) return;
            var direction = index > previous ? 1 : -1;
            for (var i = 0; i < Children.Count; i++) Children[i].ZIndex = i == index ? 1 : 0;
            Animate(Children[previous], 1, 0, 0, -direction * Travel * 0.4, LeaveTime);
            Animate(Children[index], 0, 1, direction * Travel, 0, EnterTime);

            var run = _run;
            DispatcherTimer.RunOnce(() =>
            {
                if (run == _run) HideOthers();
            }, EnterTime + TimeSpan.FromMilliseconds(40));     // 收掉舊頁也會重排,等動畫走完
        }

        private void HideOthers()
        {
            for (var i = 0; i < Children.Count; i++)
                if (i != _shown && i != _target) Children[i].IsVisible = false;
            if (_shown < Children.Count) Children[_shown].IsHitTestVisible = _shown == _target;
        }

        private static void Animate(Control page, float fromOpacity, float toOpacity,
                                    double fromX, double toX, TimeSpan duration)
        {
            if (ElementComposition.GetElementVisual(page) is not { } visual) return;
            var compositor = visual.Compositor;
            var easing = new CubicEaseOut();

            var opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0, fromOpacity, easing);
            opacity.InsertKeyFrame(1, toOpacity, easing);
            opacity.Duration = duration;
            visual.StartAnimation("Opacity", opacity);

            var offset = compositor.CreateVector3DKeyFrameAnimation();
            offset.InsertKeyFrame(0, new Vector3D(fromX, 0, 0), easing);
            offset.InsertKeyFrame(1, new Vector3D(toX, 0, 0), easing);
            offset.Duration = duration;
            visual.StartAnimation("Offset", offset);
        }
    }
}
