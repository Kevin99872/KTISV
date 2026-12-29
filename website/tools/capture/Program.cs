using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using KTISV.Services;
using KTISV.ViewModels;

namespace KTISV.Capture
{
    /// <summary>
    /// 用法:capture &lt;影片 id | shots&gt; &lt;語言代碼,見 Captions.Languages&gt; &lt;輸出資料夾&gt; &lt;暫存資料夾&gt; [ffmpeg 路徑]
    /// 一次只錄一支;整批請用 capture.ps1。不給 ffmpeg 就是試跑:只走一遍腳本,不輸出影片。
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            var (id, language, output, temp) = (args[0], args[1], args[2], args[3]);
            var ffmpeg = args.Length > 4 ? args[4] : null;
            Console.OutputEncoding = Encoding.UTF8;
            var (ui, culture, _) = Captions.Languages[language];
            Directory.CreateDirectory(output);
            Directory.CreateDirectory(temp);

            // 設定檔導到暫存資料夾,並先寫好語言(走的是程式平常的載入路徑)
            var data = Path.Combine(temp, $"appdata-{id}-{language}");
            if (Directory.Exists(data)) Directory.Delete(data, recursive: true);
            AppPaths.UseTemporary(data);
            new UiSettings { Language = ui, BlockSize = 128, SetupCompleted = id != "setup", Onboarding = id == "setup" ? 0 : 999,
                             ExclusiveMode = id == "shots" }.Save();

            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentCulture;

            var demo = new DemoData(language);
            var engine = new FakeEngine(demo);
            Platform.HostFactory = () => engine;
            Scripts.Prepare(id, engine);

            var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            AppBuilder.Configure<App>()
                .UseSkia()
                .UseHarfBuzz()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .WithInterFont()
                .SetupWithLifetime(lifetime);

            // 下拉選單平常是獨立的彈出視窗,錄影只看得到主視窗,所以改畫在同一個視窗裡
            Application.Current!.Styles.Add(new Style(x => x.OfType<Popup>())
            { Setters = { new Setter(Popup.ShouldUseOverlayLayerProperty, true) } });
            Application.Current.Styles.Add(new Style(x => x.OfType<ComboBox>().Template().OfType<Popup>())
            { Setters = { new Setter(Popup.ShouldUseOverlayLayerProperty, true) } });

            var exit = 1;
            using var stop = new CancellationTokenSource();
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await RunAsync(id, language, output, temp, ffmpeg, lifetime.MainWindow!, engine, demo);
                    exit = 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex);
                }
                finally
                {
                    stop.Cancel();
                }
            });
            Dispatcher.UIThread.MainLoop(stop.Token);
            return exit;
        }

        private static async Task RunAsync(string id, string language, string output, string temp, string? ffmpeg,
                                           Window window, FakeEngine engine, DemoData demo)
        {
            (window.Width, window.Height) = (1280, 800);
            window.Show();
            window.SetRenderScaling(ffmpeg is null && id != "shots" ? .75 : Recorder.RenderScale);

            var name = $"{id}.{language}";
            using var encoder = ffmpeg is null || id == "shots" ? null : StartEncoder(ffmpeg, Path.Combine(output, name + ".mp4"));
            var recorder = new Recorder(window, (MainWindowViewModel)window.DataContext!, engine, encoder)
            {
                StillsFolder = encoder is null ? Directory.CreateDirectory(Path.Combine(temp, "stills", name)).FullName : null,
            };
            recorder.ResetCamera();
            await recorder.Settle(1);

            if (id == "shots")
            {
                await Scripts.Shots(recorder, demo, tab => Path.Combine(output, $"shot-{tab}.{language}.webp"));
                return;
            }

            var clock = Stopwatch.StartNew();
            try
            {
                await Scripts.Run(id, recorder, demo, Path.Combine(output, name + ".webp"));
            }
            catch
            {
                recorder.Still(Path.Combine(temp, name + ".failed.webp"));
                Console.Error.WriteLine($"{name} 在 {recorder.Now:0.0} 秒失敗,畫面存在 {temp}");
                throw;
            }
            await recorder.Finish();
            if (encoder is not null)
            {
                await encoder.WaitForExitAsync();
                if (encoder.ExitCode != 0) throw new InvalidOperationException($"ffmpeg 失敗({encoder.ExitCode})");
            }

            await File.WriteAllTextAsync(Path.Combine(output, name + ".vtt"), ToVtt(recorder.Cues, language));
            await File.WriteAllTextAsync(Path.Combine(temp, name + ".json"), JsonSerializer.Serialize(new
            {
                id, width = Recorder.Width, height = Recorder.Height, duration = Math.Round(recorder.Now, 2),
                chapters = recorder.Chapters.Select(c =>
                {
                    var chapter = new Dictionary<string, object> { ["t"] = Math.Round(c.T, 2) };
                    foreach (var (code, text) in c.Title) chapter[code] = text;
                    return chapter;
                }),
            }, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            Console.WriteLine($"{name}: {recorder.Now:0.00} 秒,{recorder.FrameCount} 格,花了 {clock.Elapsed.TotalSeconds:0} 秒");
        }

        private static string ToVtt(IEnumerable<Cue> cues, string language)
        {
            static string Time(double s) => TimeSpan.FromSeconds(s).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);
            var text = new StringBuilder("WEBVTT\n");
            foreach (var cue in cues)
                text.Append($"\n{Time(cue.Start)} --> {Time(cue.End)}\n{cue.Text[language]}\n");
            return text.ToString();
        }

        /// <summary>編碼交給 NVIDIA 顯示卡(NVENC)。</summary>
        private static Process StartEncoder(string ffmpeg, string path)
        {
            var info = new ProcessStartInfo(ffmpeg) { RedirectStandardInput = true, UseShellExecute = false };
            foreach (var arg in new[]
            {
                "-y", "-hide_banner", "-loglevel", "error",
                "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{Recorder.Width}x{Recorder.Height}", "-r", $"{Recorder.Fps}", "-i", "-",
                "-vf", "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p",
                "-c:v", "h264_nvenc", "-preset", "p7", "-tune", "hq", "-rc", "vbr", "-cq", "32", "-b:v", "0", "-maxrate", "2M", "-bufsize", "4M",
                "-g", "60", "-bf", "2", "-spatial-aq", "1",
                "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
                "-an", "-movflags", "+faststart", path,
            }) info.ArgumentList.Add(arg);
            return Process.Start(info)!;
        }
    }
}
