using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using KTISV.ViewModels;

namespace KTISV.Views
{
    public partial class YouTubeTab : UserControl
    {
        private LyricsViewModel? _lyrics;

        public YouTubeTab()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            // 影片維持 16:9,但最多佔這一欄的四成五,歌詞才有地方放
            VideoFrame.SizeChanged += (_, _) => FitVideo();
            SizeChanged += (_, _) => FitVideo();
        }

        private void FitVideo()
        {
            var height = Math.Floor(Math.Min(VideoFrame.Bounds.Width * 9 / 16, Bounds.Height * 0.45));
            if (height > 0 && Math.Abs(VideoFrame.Height - height) > 0.5 || double.IsNaN(VideoFrame.Height))
                VideoFrame.Height = height;
        }

        private void OnDataContextChanged(object? sender, System.EventArgs e)
        {
            if (_lyrics is not null)
                _lyrics.PropertyChanged -= OnLyricsPropertyChanged;

            _lyrics = (DataContext as MainWindowViewModel)?.Lyrics;

            if (_lyrics is not null)
                _lyrics.PropertyChanged += OnLyricsPropertyChanged;
        }

        /// <summary>
        /// 讓正在唱的那一行保持在畫面內。
        ///
        /// 捲動只能在 View 做 —— ViewModel 不該知道 ListBox 的存在。
        /// 使用者關掉「自動捲動」時就不干預,讓他自己翻。
        /// </summary>
        private void OnLyricsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(LyricsViewModel.CurrentLine)) return;
            if (_lyrics is null || !_lyrics.AutoScroll) return;

            var line = _lyrics.CurrentLine;
            if (line is null) return;

            // 排到 UI 佇列尾端:此刻項目容器可能還沒產生出來
            Dispatcher.UIThread.Post(
                () => ScrollTo(line),
                DispatcherPriority.Background);
        }

        private int _scrollRun;

        /// <summary>把這一行平順地捲到中間。離得太遠(跳轉)就直接過去。</summary>
        private void ScrollTo(LyricLineViewModel line)
        {
            var run = ++_scrollRun;
            var top = TopLevel.GetTopLevel(this);
            if (LyricsList.ContainerFromItem(line) is not { } row
                || LyricsList.Scroll is not ScrollViewer viewer
                || top is null || !IsEffectivelyVisible
                || row.TranslatePoint(default, viewer) is not { } place)
            {
                LyricsList.ScrollIntoView(line);
                return;
            }

            var from = viewer.Offset.Y;
            var limit = Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
            var to = Math.Clamp(from + place.Y - (viewer.Viewport.Height - row.Bounds.Height) / 2, 0, limit);
            if (Math.Abs(to - from) < 1) return;
            if ((DataContext as MainWindowViewModel)?.MotionEnabled != true)
            {
                viewer.Offset = viewer.Offset.WithY(to);
                return;
            }

            TimeSpan? began = null;
            void Step(TimeSpan now)
            {
                if (run != _scrollRun) return;
                began ??= now;
                var t = Math.Min(1, (now - began.Value).TotalMilliseconds / 320);
                viewer.Offset = viewer.Offset.WithY(from + (to - from) * (1 - Math.Pow(1 - t, 3)));
                if (t < 1) top.RequestAnimationFrame(Step);
            }
            top.RequestAnimationFrame(Step);
        }
    }
}
