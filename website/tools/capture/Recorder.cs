using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KTISV.ViewModels;
using SkiaSharp;
using L = KTISV.Services.Localization;

namespace KTISV.Capture
{
    public sealed record Cue(double Start, double End, Dictionary<string, string> Text);
    public sealed record Chapter(double T, Dictionary<string, string> Title);

    /// <summary>
    /// 逐格驅動真正的視窗:滑鼠與鍵盤走 Headless 的輸入(真的命中測試、真的觸發指令),
    /// 每一格把 2x 的畫面裁切縮放到輸出大小(鏡頭)、疊上游標,送進 ffmpeg。
    ///
    /// 所有動作都用固定的格數,中英文兩份影片才會有相同的時間軸。
    /// </summary>
    public sealed class Recorder(Window window, MainWindowViewModel vm, FakeEngine engine, Process? encoder)
    {
        public const int Width = 1600, Height = 1000, Fps = 30;
        public const double RenderScale = 2;
        private const double Dt = 1.0 / Fps;

        public Window Window => window;
        public MainWindowViewModel Vm => vm;
        public FakeEngine Engine => engine;

        /// <summary>試跑時每兩秒存一張小圖到這裡,先看構圖再正式錄。</summary>
        public string? StillsFolder { get; init; }

        public int FrameCount { get; private set; }
        public double Now => FrameCount * Dt;
        public List<Cue> Cues { get; } = [];
        public List<Chapter> Chapters { get; } = [];

        // ── 影格 ────────────────────────────────────────────────────────
        private readonly SKSurface _surface = SKSurface.Create(
            new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        private readonly BlockingCollection<byte[]> _queue = new(12);
        private readonly ConcurrentBag<byte[]> _pool = [];
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private Task? _writer;
        private double _deadline;
        private string? _posterPath;

        /// <summary>
        /// 前進一格。介面的動畫走真實時鐘,所以這裡也照真實時間放慢,動畫速度才會正確。
        /// </summary>
        /// <param name="idle">這一格沒有操作:介面每兩格才更新一次,省下一半的算圖(鏡頭與游標照樣每格動)。</param>
        public async Task Frame(bool record = true, bool idle = false)
        {
            StepCamera();
            _pending += Dt;
            if (!idle || _image is null || FrameCount % 2 == 0)
            {
                engine.Tick(_pending);
                _pending = 0;
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                if (record && encoder is not null) Capture();
            }

            if (record)
            {
                if (encoder is not null)
                {
                    Compose();
                    Send();
                }
                else if (StillsFolder is { } folder && FrameCount % 60 == 45)
                {
                    Still(System.IO.Path.Combine(folder, $"{FrameCount / Fps:000}.webp"));
                }
                FrameCount++;
            }

            _deadline = Math.Max(_deadline + 1000 * Dt, _clock.Elapsed.TotalMilliseconds - 1000 * Dt);
            var wait = _deadline - _clock.Elapsed.TotalMilliseconds;
            if (wait > 1) await Task.Delay((int)wait);
        }

        public async Task Wait(double seconds)
        {
            for (var i = 0; i < Math.Round(seconds * Fps); i++) await Frame(idle: true);
        }

        /// <summary>不錄影,只讓介面跑到穩定(開場前的準備)。</summary>
        public async Task Settle(double seconds)
        {
            for (var i = 0; i < seconds * Fps; i++) await Frame(record: false);
        }

        private double _pending;
        private SKImage? _image;

        private unsafe void Capture()
        {
            using var frame = window.GetLastRenderedFrame() ?? throw new InvalidOperationException("沒有畫面");
            using var locked = frame.Lock();
            var type = locked.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? SKColorType.Rgba8888 : SKColorType.Bgra8888;
            var info = new SKImageInfo(locked.Size.Width, locked.Size.Height, type, SKAlphaType.Premul);
            _image?.Dispose();
            _image = SKImage.FromPixelCopy(info, locked.Address, locked.RowBytes);
        }

        private void Compose()
        {
            var canvas = _surface.Canvas;
            var view = View;
            var pixels = _image!.Width / window.Width;
            var source = SKRect.Create((float)(view.X * pixels), (float)(view.Y * pixels),
                                       (float)(view.Width * pixels), (float)(view.Height * pixels));
            using var paint = new SKPaint { IsAntialias = true };
            // 縮小倍率最多 1.6,雙線性就會用到每一個來源像素;雙三次在 CPU 上要慢十倍以上
            var sampling = new SKSamplingOptions(SKFilterMode.Linear);
            canvas.DrawImage(_image, source, new SKRect(0, 0, Width, Height), sampling, paint);
            DrawCursor(canvas, view);
            if (_card > 0) Card?.Invoke(canvas, (float)Ease(_card), Now - _cardStart);
            canvas.Flush();
        }

        private void Send()
        {
            if (_posterPath is { } path)
            {
                _posterPath = null;
                SaveWebp(_surface.Snapshot(), path, 88);
            }
            _writer ??= Task.Run(() =>
            {
                var stream = encoder!.StandardInput.BaseStream;
                foreach (var bytes in _queue.GetConsumingEnumerable())
                {
                    stream.Write(bytes);
                    _pool.Add(bytes);
                }
                stream.Close();
            });
            if (!_pool.TryTake(out var buffer)) buffer = new byte[Width * Height * 4];
            using var pixels = _surface.PeekPixels();
            pixels.GetPixelSpan().CopyTo(buffer);
            _queue.Add(buffer);
        }

        public async Task Finish()
        {
            EndCue();
            _queue.CompleteAdding();
            if (_writer is not null) await _writer;
        }

        /// <summary>把下一格存成封面。</summary>
        public void Poster(string path) => _posterPath = path;

        /// <summary>試跑時看某一刻的畫面(含鏡頭與游標)。</summary>
        public void Still(string path)
        {
            Capture();
            Compose();
            SaveWebp(_surface.Snapshot(), path, 85);
        }

        /// <summary>整個視窗的 2x 靜態截圖(沒有游標、沒有鏡頭)。</summary>
        public void Screenshot(string path)
        {
            Capture();
            SaveWebp(_image!, path, 90);
            _image = null;
        }

        private static void SaveWebp(SKImage image, string path, int quality)
        {
            using (image)
            using (var data = image.Encode(SKEncodedImageFormat.Webp, quality))
            using (var file = File.Create(path))
                data.SaveTo(file);
        }

        // ── 字幕與章節 ──────────────────────────────────────────────────
        private (double Start, Dictionary<string, string> Text)? _cue;

        /// <summary>開始一句字幕;有給標題就同時開一個章節。前一句至少停留到讀得完。</summary>
        public async Task Say(string zh, string en, string? titleZh = null, string? titleEn = null)
        {
            if (_cue is { } previous)
            {
                // 每種語言都要讀得完,而且所有語言的時間軸要一樣
                var needed = previous.Text.Max(x => 1.0 + x.Value.Length * x.Key switch
                {
                    "zh" or "zh-hans" => .17,
                    "ja" => .11,
                    "ko" => .1,
                    _ => .055,
                });
                await Wait(previous.Start + needed - Now);
                EndCue();
            }
            if (titleZh is not null) Chapters.Add(new Chapter(Now, Captions.All(titleZh, titleEn!)));
            _cue = (Now, Captions.All(zh, en));
        }

        private void EndCue()
        {
            if (_cue is { } cue) Cues.Add(new Cue(cue.Start, Now, cue.Text));
            _cue = null;
        }

        // ── 說明字卡(Discord 那一側用)─────────────────────────────────
        public Action<SKCanvas, float, double>? Card { get; set; }
        private double _card, _cardStart;
        private int _cardDirection;

        public void ShowCard() { _cardDirection = 1; _cardStart = Now; }
        public void HideCard() => _cardDirection = -1;

        // ── 鏡頭 ────────────────────────────────────────────────────────
        private (double X, double Y, double W) _from, _to, _camera;
        private double _cameraT = 1, _cameraSeconds = 1;
        private double Aspect => (double)Height / Width;

        private Rect View => new(_camera.X - _camera.W / 2, _camera.Y - _camera.W * Aspect / 2, _camera.W, _camera.W * Aspect);

        public static double Ease(double t) => t < .5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;

        private void StepCamera()
        {
            _card = Math.Clamp(_card + _cardDirection * Dt / .45, 0, 1);
            _ripple = _ripple < 0 ? -1 : _ripple + Dt / .5;
            if (_ripple > 1) _ripple = -1;
            if (_cameraT >= 1) return;
            _cameraT = Math.Min(1, _cameraT + Dt / _cameraSeconds);
            var e = Ease(_cameraT);
            var w = _from.W * Math.Pow(_to.W / _from.W, e);
            _camera = (_from.X + (_to.X - _from.X) * e, _from.Y + (_to.Y - _from.Y) * e, w);
            Clamp(ref _camera);
        }

        private void Clamp(ref (double X, double Y, double W) c)
        {
            var (bw, bh) = (window.Width, window.Height);
            c.W = Math.Min(c.W, Math.Min(bw, bh / Aspect));
            var h = c.W * Aspect;
            c.X = Math.Clamp(c.X, c.W / 2, bw - c.W / 2);
            c.Y = Math.Clamp(c.Y, h / 2, bh - h / 2);
        }

        /// <summary>鏡頭移到這些控制項的中央,畫面寬度為 <paramref name="width"/>(DIP)。不等它到位。</summary>
        public void Look(double width, params Control[] targets) => Look(width, 0, 0, targets);

        public void Look(double width, double dx, double dy, params Control[] targets)
        {
            var boxes = targets.Select(Box).ToList();
            var box = boxes.Aggregate((a, b) => a.Union(b));
            GoTo((box.Center.X + dx, box.Center.Y + dy, width), 1.1);
        }

        public void LookWide(double seconds = 1.1) => GoTo((window.Width / 2, window.Height / 2, window.Width), seconds);

        private void GoTo((double, double, double) target, double seconds)
        {
            var c = target;
            Clamp(ref c);
            (_from, _to, _cameraT, _cameraSeconds) = (_camera, c, 0, seconds);
        }

        public void ResetCamera()
        {
            _camera = (window.Width / 2, window.Height / 2, window.Width);
            _cameraT = 1;
            _cursor = new Point(window.Width * .55, window.Height * .62);
        }

        // ── 游標 ────────────────────────────────────────────────────────
        private Point _cursor;
        private Point _rippleAt;
        private double _ripple = -1;
        private bool _down;

        private static readonly SKPath Arrow = SKPath.ParseSvgPathData("M0 0 L0 17.2 L4.1 13.4 L6.8 19.6 L9.5 18.4 L6.9 12.4 L12.4 12.2 Z");

        private void DrawCursor(SKCanvas canvas, Rect view)
        {
            var scale = Width / view.Width;
            SKPoint At(Point p) => new((float)((p.X - view.X) * scale), (float)((p.Y - view.Y) * scale));
            if (_ripple >= 0)
            {
                var c = At(_rippleAt);
                using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 4,
                                               Color = SKColors.White.WithAlpha((byte)(200 * (1 - _ripple))) };
                canvas.DrawCircle(c, (float)(10 + 34 * Math.Sqrt(_ripple)), ring);
            }
            var p = At(_cursor);
            canvas.Save();
            canvas.Translate(p.X, p.Y);
            canvas.Scale((float)((_down ? 1.75 : 1.95) * Math.Pow(scale / 1.25, .35)));
            using var shadow = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, 90),
                                             ImageFilter = SKImageFilter.CreateBlur(1.2f, 1.2f) };
            canvas.Translate(.6f, 1.2f);
            canvas.DrawPath(Arrow, shadow);
            canvas.Translate(-.6f, -1.2f);
            using var fill = new SKPaint { IsAntialias = true, Color = SKColors.White };
            using var edge = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.3f,
                                           StrokeJoin = SKStrokeJoin.Round, Color = new SKColor(20, 20, 24) };
            canvas.DrawPath(Arrow, fill);
            canvas.DrawPath(Arrow, edge);
            canvas.Restore();
        }

        public async Task MoveTo(Control target, double fx = .5, double fy = .5, double seconds = .8) =>
            await MoveTo(PointOf(target, fx, fy), seconds);

        public async Task MoveTo(Point to, double seconds = .8)
        {
            var from = _cursor;
            var frames = (int)Math.Round(seconds * Fps);
            for (var i = 1; i <= frames; i++)
            {
                _cursor = from + (to - from) * Ease(i / (double)frames);
                window.MouseMove(_cursor, _down ? RawInputModifiers.LeftMouseButton : RawInputModifiers.None);
                await Frame();
            }
        }

        public async Task Click(Control target, double fx = .5, double fy = .5, double seconds = .8)
        {
            await MoveTo(target, fx, fy, seconds);
            // 移動期間版面可能還在變(例如捲動),按下前再對準一次
            _cursor = PointOf(target, fx, fy);
            window.MouseMove(_cursor, RawInputModifiers.None);
            await Wait(.15);
            await Press();
            await Wait(.12);
            await Release();
            await Wait(.35);
        }

        private Task Press()
        {
            _down = true;
            (_rippleAt, _ripple) = (_cursor, 0);
            window.MouseDown(_cursor, MouseButton.Left, RawInputModifiers.None);
            return Task.CompletedTask;
        }

        private Task Release()
        {
            _down = false;
            window.MouseUp(_cursor, MouseButton.Left, RawInputModifiers.None);
            return Task.CompletedTask;
        }

        /// <summary>勾選框點在方框上。</summary>
        public Task Tick(CheckBox box) => Click(box, Math.Min(.5, 11 / box.Bounds.Width));

        /// <summary>按住滑塊拖到目標值。</summary>
        public async Task Drag(Slider slider, double value, double seconds = 1.6)
        {
            var thumb = slider.GetVisualDescendants().OfType<Thumb>().First(t => t.IsEffectivelyVisible);
            await MoveTo(thumb);
            await Wait(.1);
            await Press();
            await Wait(.15);
            var travel = (value - slider.Value) / (slider.Maximum - slider.Minimum);
            var delta = slider.Orientation == Avalonia.Layout.Orientation.Vertical
                ? new Vector(0, -travel * (slider.Bounds.Height - thumb.Bounds.Height))
                : new Vector(travel * (slider.Bounds.Width - thumb.Bounds.Width), 0);
            await MoveTo(_cursor + delta, seconds);
            await Release();
            await Wait(.3);
        }

        /// <summary>打開下拉選單、移到項目、點下去。</summary>
        public async Task Choose(ComboBox combo, int index, double pause = .5)
        {
            await Click(combo, .8);
            await Wait(pause);
            var item = combo.ContainerFromIndex(index) ?? throw new InvalidOperationException("選單沒有打開");
            await Click(item, .4);
        }

        /// <summary>打字。總時間固定,不隨字數改變。</summary>
        public async Task Type(string text, double seconds = 1.5)
        {
            var frames = (int)Math.Round(seconds * Fps);
            var typed = 0;
            for (var i = 1; i <= frames; i++)
            {
                var upTo = (int)Math.Round(text.Length * i / (double)frames);
                if (upTo > typed) window.KeyTextInput(text[typed..upTo]);
                typed = upTo;
                await Frame();
            }
        }

        public void SelectAll(TextBox box) => box.SelectAll();

        /// <summary>把目標捲到視窗的指定高度(0–1)。</summary>
        public async Task ScrollTo(Control target, double fraction, double seconds = .9)
        {
            var viewer = target.GetVisualAncestors().OfType<ScrollViewer>()
                .First(v => v.Extent.Height > v.Viewport.Height + 1);
            var from = viewer.Offset.Y;
            var y = target.TranslatePoint(default, viewer)!.Value.Y;
            var to = Math.Clamp(from + y - fraction * viewer.Viewport.Height, 0, viewer.Extent.Height - viewer.Viewport.Height);
            var frames = (int)Math.Round(seconds * Fps);
            for (var i = 1; i <= frames; i++)
            {
                viewer.Offset = new Vector(0, from + (to - from) * Ease(i / (double)frames));
                await Frame();
            }
        }

        // ── 找控制項 ────────────────────────────────────────────────────
        private Point PointOf(Control c, double fx, double fy) =>
            c.TranslatePoint(new Point(c.Bounds.Width * fx, c.Bounds.Height * fy), window)
            ?? throw new InvalidOperationException($"{c} 不在畫面上");

        private Rect Box(Control c) => new(PointOf(c, 0, 0), PointOf(c, 1, 1));

        public IEnumerable<T> All<T>() where T : Control =>
            window.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible);

        /// <summary>找文字(中文原文當鍵,英文介面自動換成譯文)。</summary>
        public TextBlock Text(string key, int nth = 0) => Nth(All<TextBlock>().Where(t => t.Text == L.T(key)), key, nth);

        public Button Button(string key, int nth = 0) =>
            Nth(All<Button>().Where(b => (b.Content as string ?? Avalonia.Automation.AutomationProperties.GetName(b)) == L.T(key)), key, nth);

        public CheckBox Check(string key) => Nth(All<CheckBox>().Where(b => b.Content is string s && s == L.T(key)), key, 0);

        public Expander Expander(string key) => Nth(All<Expander>().Where(b => b.Header is string s && s == L.T(key)), key, 0);

        /// <summary>用名稱找分頁,之後多加分頁也不會點錯。</summary>
        public ListBoxItem Tab(string key) =>
            Nth(All<ListBoxItem>().Where(t => Avalonia.Automation.AutomationProperties.GetName(t) == L.T(key)), key, 0);

        /// <summary>清單裡的項目(不含側欄的導覽項目)。</summary>
        public ListBoxItem FirstResult() => Nth(All<ListBoxItem>().Where(t =>
            t.GetVisualAncestors().OfType<ListBox>().First().Classes.Contains("nav") == false), "搜尋結果", 0);

        /// <summary>和這段標籤文字在同一列(Grid)裡的滑桿。</summary>
        public Slider SliderOf(string label) => Text(label).GetVisualAncestors().OfType<Grid>()
            .SelectMany(g => g.GetVisualDescendants().OfType<Slider>()).First(s => s.IsEffectivelyVisible);

        public ComboBox Combo(object items) => Nth(All<ComboBox>().Where(c => ReferenceEquals(c.ItemsSource, items)), "ComboBox", 0);

        /// <summary>包住這個控制項的卡片。</summary>
        public Border CardOf(Control inner) => inner.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("card"));

        public Border PanelOf(Control inner) => inner.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("panel"));

        private static T Nth<T>(IEnumerable<T> found, string key, int nth) =>
            found.Skip(nth).FirstOrDefault() ?? throw new InvalidOperationException($"畫面上找不到「{key}」");
    }
}
