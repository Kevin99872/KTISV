using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.VisualTree;
using SkiaSharp;
using L = KTISV.Services.Localization;

namespace KTISV.Capture
{
    /// <summary>每支影片的腳本。字幕只講畫面上正在發生的事,步驟以介面的實際行為為準。</summary>
    public static class Scripts
    {
        /// <summary>程式啟動前的引擎狀態 —— 啟動時會照平常的流程讀進介面。</summary>
        public static void Prepare(string id, FakeEngine e)
        {
            e.Running = id != "setup";
            switch (id)
            {
                case "setup":
                    e.HasVirtualMic = false;
                    e.Saved = null;
                    break;
                case "discord":
                    e.Saved = (DemoData.Headphones, null, DemoData.Microphone);
                    break;
                case "latency":
                    e.MonitorSelf = true;
                    break;
                case "shots":
                    e.MonitorSelf = true;
                    e.RemoveVocals = true;
                    e.EchoOn = true;
                    e.Pitch = -2;
                    e.MusicEq.SetGains([4, 3, 1.5, 0, -1.5, -2, -1, 1, 3, 4]);
                    e.MicEq.SetGains([-6, -4, -1, 0, 1, 2.5, 3, 2, 1, -1]);
                    break;
            }
        }

        public static async Task Run(string id, Recorder r, DemoData demo, string poster)
        {
            if (id is not ("overview" or "song" or "setup"))
            {
                r.Engine.FinishLoad(demo.Songs[0], 44);
                r.Engine.EmitLyrics();
            }
            switch (id)
            {
                case "overview": await Overview(r, demo, poster); break;
                case "setup": await Setup(r, poster); break;
                case "song": await SongVideo(r, demo, poster); break;
                case "vocal": await Vocal(r, poster); break;
                case "discord": await Discord(r, poster); break;
                case "eq": await Eq(r, poster); break;
                case "latency": await Latency(r, poster); break;
                default: throw new ArgumentException($"沒有這支影片: {id}");
            }
            await r.Wait(1.6);
        }

        private static async Task GoTab(Recorder r, string tab)
        {
            r.LookWide();
            await r.Click(r.Tab(tab), seconds: 1.0);
        }

        private static async Task Search(Recorder r, DemoData demo)
        {
            var box = r.All<TextBox>().First();
            r.Look(760, 0, 170, box);
            await r.Click(box, .3);
            await r.Type(demo.Query);
            await r.Wait(.2);
            await r.Click(r.Button("搜尋 / 載入"), seconds: .6);
            await r.Wait(1.3);
        }

        // ── 1. 總覽 ─────────────────────────────────────────────────────
        private static async Task Overview(Recorder r, DemoData demo, string poster)
        {
            await r.Say("輸入歌名,按「搜尋 / 載入」", "Type a song name and press Search / Load", "搜尋歌曲", "Search for a song");
            await r.Wait(.8);
            await Search(r, demo);

            await r.Say("點一首,載入完就會開始播放", "Click a result. It loads and starts playing", "載入並播放", "Load and play");
            await r.Click(r.FirstResult(), .3);
            r.LookWide();
            await r.Wait(3.6);

            await r.Say("歌詞會跟著播放位置捲動", "Lyrics follow the playback", "歌詞同步", "Follow the lyrics");
            r.Look(800, 0, -70, r.CardOf(r.Text("歌詞")));
            await r.Wait(4);
            r.Poster(poster);

            await r.Say("在「卡拉 OK」勾「剝離人聲」,只留伴奏", "On the Karaoke page, tick Remove vocals to keep only the backing",
                        "剝離人聲", "Remove the vocals");
            await GoTab(r, "卡拉 OK");
            var remove = r.Check("剝離人聲(留伴奏 · 卡拉 OK)");
            r.Look(720, 0, 60, r.PanelOf(remove));
            await r.Tick(remove);
            await r.Wait(.8);

            await r.Say("太高或太低,就用 ♭ / ♯ 換 key", "Too high or too low? Shift the key with ♭ / ♯", "升降 key", "Change the key");
            await r.Click(r.Button("♯"));
            await r.Click(r.Button("♯"), seconds: .3);
            await r.Wait(.6);

            await r.Say("同一份混音分成兩路:你的耳機,和給 Discord 的虛擬麥克風", "One mix, two outputs: your headphones and a virtual mic for Discord",
                        "兩路輸出", "Two outputs");
            r.Look(720, 0, 60, r.Combo(r.Vm.OutputDevices), VirtualMic(r));
            await r.MoveTo(r.Combo(r.Vm.OutputDevices), .5, 1.6);
            await r.Wait(.6);
            await r.MoveTo(VirtualMic(r), .5, 1.6);
            await r.Wait(2.6);

            await r.Say("「EQ 調整」裡,音樂和麥克風各有一組 EQ", "The Equalizer tab has separate EQs for music and mic", "EQ 調整", "Tune the EQ");
            await GoTab(r, "EQ 調整");
            await r.Click(r.Button("微笑曲線"));
            await r.Wait(1.4);

            await r.Say("語言、外觀和延遲,都在「其他設定」", "Language, appearance and latency are under Settings", "其他設定", "Other settings");
            await GoTab(r, "其他設定");
            await r.Wait(1.6);
        }

        // ── 2. 首次設定 ─────────────────────────────────────────────────
        private static async Task Setup(Recorder r, string poster)
        {
            Button Next() => r.All<Button>().First(b => b.Content as string == r.Vm.WizardNextText);

            await r.Say("第一次開啟,精靈會帶你走完設定", "On first launch, a wizard walks you through setup", "設定精靈", "Setup wizard");
            r.Poster(poster);
            await r.Wait(1.8);
            await r.Click(Next(), seconds: .9);

            await r.Say("先挑喜歡的外觀,改了立刻套用", "Pick a look you like. It applies at once", "挑外觀", "Pick a look");
            await r.Wait(2.2);
            await r.Click(Next(), seconds: .8);

            await r.Say("選唱歌用的麥克風,和自己聽的耳機", "Choose the microphone you sing into and the headphones you listen on", "選聲音裝置", "Pick devices");
            await r.Choose(r.Combo(r.Vm.InputDevices), IndexOf(r.Vm.InputDevices, DemoData.Microphone), .9);
            await r.Choose(r.Combo(r.Vm.OutputDevices), IndexOf(r.Vm.OutputDevices, DemoData.Headphones), .9);
            await r.Click(Next(), seconds: .8);

            await r.Say("要給 Discord 聽就按「安裝虛擬麥克風」,只自己唱可以跳過", "For Discord, press Install virtual microphone. Singing alone? Skip it", "安裝虛擬麥克風", "Install the virtual mic");
            // 只移過去、不按下去:真的按會在錄影的電腦上執行安裝程式。底下照實際流程演出畫面
            r.Vm.CanInstallBundledDriver = true;
            await r.Wait(.2);
            await r.MoveTo(r.Button("安裝虛擬麥克風(需要系統管理員權限)"));
            await r.Wait(1.6);

            await r.Say("Windows 詢問權限時按「是」,USB 裝置會斷線一兩秒", "Choose Yes when Windows asks. USB devices drop out for a second or two", "同意權限", "Allow it");
            r.Vm.IsInstallingDriver = true;
            r.Vm.SetupMessage = L.T("正在安裝虛擬麥克風元件,約需一分鐘…請在 UAC 對話框按「是」。");
            await r.Wait(2.6);
            r.Vm.IsInstallingDriver = false;
            r.Engine.HasVirtualMic = true;
            r.Vm.RecheckDevicesCommand.Execute(null);
            await r.Wait(2);
            await r.Click(Next(), seconds: .8);

            await r.Say("要不要在歌詞下方顯示影片,在這裡決定", "Decide whether to show the video under the lyrics", "YouTube 播放", "YouTube playback");
            await r.Wait(2.2);
            await r.Click(Next(), seconds: .8);

            await r.Say("最後確認一次,按完就可以開唱", "Check the summary, then you're ready to sing", "完成", "Done");
            await r.Wait(2.6);
            await r.Click(Next(), seconds: .8);
            await r.Wait(2);
        }

        /// <summary>「兩路輸出」有兩個裝置選單,第二個是虛擬麥克風。</summary>
        private static ComboBox VirtualMic(Recorder r) =>
            r.All<ComboBox>().Last(c => ReferenceEquals(c.ItemsSource, r.Vm.OutputDevices));

        private static int IndexOf(System.Collections.Generic.IEnumerable<Models.AudioDevice> devices, int index) =>
            devices.ToList().FindIndex(d => d.Index == index);

        // ── 3. 選歌與歌詞 ───────────────────────────────────────────────
        private static async Task SongVideo(Recorder r, DemoData demo, string poster)
        {
            await r.Say("還沒搜尋時,清單列出本機留存的歌,點一下就能載入", "Before you search, the list shows songs saved on this computer", "本機的歌", "Saved songs");
            r.Look(760, 0, 170, r.All<TextBox>().First());
            await r.Wait(3.2);

            await r.Say("輸入歌名,按「搜尋 / 載入」", "Type a song name and press Search / Load", "用關鍵字搜尋", "Search by keyword");
            await r.Wait(.6);
            await Search(r, demo);

            await r.Say("按「＋ 歌單」,把想唱的排進去", "Press ＋ Playlist to line up the ones you want to sing", "加入歌單", "Add to the playlist");
            await r.Click(r.Button("加入歌單", 0));
            await r.Click(r.Button("加入歌單", 4), seconds: .6);
            r.LookWide();
            await r.Wait(1.4);

            await r.Say("也可以直接貼上 YouTube 網址", "You can also paste a YouTube link", "貼上網址", "Paste a link");
            var box = r.All<TextBox>().First();
            r.Look(760, 0, 170, box);
            await r.Click(box, .3);
            r.SelectAll(box);
            await r.Wait(.3);
            await r.Type(demo.PastedUrl, .1);
            await r.Wait(.7);
            await r.Click(r.Button("搜尋 / 載入"), seconds: .6);

            await r.Say("載入完會自動播放(影片縮短了等待時間)", "It plays once loaded (waiting time shortened here)");
            r.LookWide();
            await r.Wait(3.6);

            await r.Say("歌詞會自動捲動,字級可以放大", "Lyrics scroll on their own, and you can enlarge them", "歌詞捲動", "Scrolling lyrics");
            r.Look(800, 0, -70, r.CardOf(r.Text("歌詞")));
            await r.Drag(r.SliderOf("字級"), 28);
            await r.Wait(3.6);
            r.Poster(poster);
            await r.Wait(1);

            await r.Say("按 ▶ 播歌單裡的歌,播完自動接下一首", "Press ▶ to play from the playlist. The next song follows", "播放歌單", "Play the playlist");
            var playlist = r.CardOf(r.Check("播完自動下一首"));
            var play = playlist.GetVisualDescendants().OfType<Button>().First(b => b.Content is PathIcon icon && icon.Classes.Contains("ico-play"));
            r.Look(760, 0, 60, play);
            await r.Click(play);
            await r.Wait(1.2);
            r.LookWide();
            await r.Wait(3);
        }

        // ── 4. 剝離人聲與變調 ───────────────────────────────────────────
        private static async Task Vocal(Recorder r, string poster)
        {
            await GoTab(r, "卡拉 OK");
            var remove = r.Check("剝離人聲(留伴奏 · 卡拉 OK)");
            await r.Say("勾「剝離人聲」,只留下伴奏", "Tick Remove vocals to keep only the backing", "剝離人聲", "Remove the vocals");
            r.Look(720, 0, 60, r.PanelOf(remove));
            await r.Tick(remove);
            await r.Wait(.8);

            await r.Say("預設是即時分離,邊播邊處理", "The default engine works live, while the song plays", "選分離引擎", "Choose an engine");
            var engines = r.Combo(r.Vm.SeparationEngines);
            await r.Click(engines, .8);
            await r.Wait(1.2);
            await r.Say("想要更乾淨,可以改選離線處理,但要先跑完整首", "Offline engines sound cleaner, but process the whole song first");
            await r.MoveTo(engines.ContainerFromIndex(2)!, .4);
            await r.Wait(1.6);
            await r.Click(engines.ContainerFromIndex(0)!, .4);

            await r.Say("展開「進階調整」,把鼓和貝斯找回來", "Open Advanced to bring back drums and bass", "保留低頻與高頻", "Keep lows and highs");
            var advanced = r.Expander("進階調整");
            await r.Click(advanced, .3, seconds: .6);
            r.Look(720, 0, 40, r.PanelOf(advanced));
            await r.Wait(.8);
            r.Poster(poster);
            await r.Say("貝斯變薄?「保留低頻」往右拉", "Thin bass? Drag Keep lows to the right");
            await r.Drag(r.SliderOf("保留低頻"), 300);
            await r.Say("鈸不夠亮?「保留高頻」往左拉", "Dull cymbals? Drag Keep highs to the left");
            await r.Drag(r.SliderOf("保留高頻"), 6500);

            await r.Say("唱不上去,按 ♭ 降 key,一次半音", "Too high? Press ♭ to go down a semitone", "升降 key", "Change the key");
            await r.ScrollTo(r.Button("♭"), .45);
            r.Look(720, 0, 20, r.PanelOf(r.Button("♭")));
            await r.Click(r.Button("♭"));
            await r.Click(r.Button("♭"), seconds: .3);
            await r.Say("只動音樂:速度不變,你的聲音也不變", "Only the music changes. Its speed and your voice stay the same");
            await r.Wait(2);
            await r.Say("按「原調」就回到原本的 key", "Press Original to go back to the original key", "回到原調", "Back to the original key");
            await r.Click(r.Button("原調"));
            await r.Wait(.8);
        }

        // ── 5. 送進 Discord ─────────────────────────────────────────────
        private static async Task Discord(Recorder r, string poster)
        {
            await GoTab(r, "卡拉 OK");
            var virtualMic = VirtualMic(r);
            await r.Say("KTISV 的「虛擬麥克風」選 KTISV Virtual Mic", "In KTISV, set Virtual mic to KTISV Virtual Mic", "選虛擬麥克風", "Pick the virtual mic");
            r.Look(760, 0, 60, r.Combo(r.Vm.OutputDevices), virtualMic);
            await r.Choose(virtualMic, IndexOf(r.Vm.OutputDevices, DemoData.VirtualMic), .9);

            await r.Say("底下的電平表會動,就代表聲音送出去了", "If the meter below it moves, sound is going out", "看電平表", "Watch the meter");
            await r.MoveTo(virtualMic, .5, 1.7);
            r.Poster(poster);
            await r.Wait(2);

            r.Card = DiscordCard;
            r.ShowCard();
            await r.Say("KTISV 開著時,Discord 的輸入裝置也選 KTISV Virtual Mic", "With KTISV open, pick KTISV Virtual Mic as Discord's input device too", "設定 Discord", "Set up Discord");
            await r.Wait(3);
            await r.Say("再關掉回音消除和雜訊抑制,否則歌會被當成噪音削掉", "Turn off echo cancellation and noise suppression, or they'll cut the music");
            await r.Wait(4);
            r.HideCard();
            await r.Wait(.6);

            await r.Say("對方說歌聲沒對上拍子?展開「對時」", "Friends hear you off the beat? Open the sync section", "套用建議起點", "Apply the suggested start");
            var sync = r.Expander("歌聲與音樂對不上時(對時)");
            r.LookWide();
            await r.ScrollTo(sync, .5);
            await r.Click(sync, .3);
            await r.ScrollTo(sync, .08);
            var suggest = r.Button("套用建議起點");
            r.Look(760, 0, 20, sync);
            await r.Wait(.4);
            await r.Say("按「套用建議起點」", "Press Use suggestion");
            await r.Click(suggest);
            await r.Wait(.8);

            await r.Say("還差一點,就拉滑桿微調", "Still a little off? Fine-tune with the slider", "微調對時", "Fine-tune the sync");
            await r.Drag(r.SliderOf("DC 對時"), 72, 1.2);
            await r.Wait(.6);

            await r.Say("按「儲存設定」,下次開啟就會記得", "Press Save settings to keep it for next time", "儲存設定", "Save settings");
            r.LookWide();
            await r.ScrollTo(sync, .9);
            await r.Click(r.Button("儲存設定"));
            await r.Wait(1);
        }

        private static void DiscordCard(SKCanvas canvas, float alpha, double time)
        {
            var family = Captions.Languages.Values.First(x => x.Ui == L.Current).Font;
            using var layer = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * alpha)) };
            canvas.SaveLayer(layer);
            canvas.Clear(new SKColor(0x12, 0x14, 0x18));
            using var face = SKTypeface.FromFamilyName(family, SKFontStyle.Normal);
            using var bold = SKTypeface.FromFamilyName(family, SKFontStyle.Bold);
            using var titleFont = new SKFont(bold, 58);
            using var rowFont = new SKFont(face, 44);
            using var valueFont = new SKFont(bold, 44);
            using var strong = new SKPaint { IsAntialias = true, Color = new SKColor(0xee, 0xf3, 0xf9) };
            // Discord 自己的介面用語,跟 KTISV 的翻譯表無關
            var (title, input, line, echo, noise, off) = L.Current switch
            {
                L.English => ("In Discord: Voice settings", "Input device", "Line", "Echo cancellation", "Noise suppression", "Off"),
                L.SimplifiedChinese => ("在 Discord 的语音设置里", "输入设备", "线路", "回声消除", "噪音抑制", "关闭"),
                L.Japanese => ("Discord の音声設定", "入力デバイス", "ライン", "エコー除去", "ノイズ抑制", "オフ"),
                L.Korean => ("Discord 음성 설정", "입력 장치", "라인", "반향 제거", "잡음 제거", "끔"),
                L.Spanish => ("En Discord: ajustes de voz", "Dispositivo de entrada", "Línea", "Cancelación de eco", "Supresión de ruido", "No"),
                _ => ("在 Discord 的語音設定裡", "輸入裝置", "線路", "回音消除", "雜訊抑制", "關閉"),
            };
            canvas.DrawText(title, 200, 300, titleFont, strong);
            (string, string, double)[] rows = [(input, $"{line} (KTISV Virtual Mic)", .5), (echo, off, 4.4), (noise, off, 5.0)];
            var y = 440f;
            foreach (var (label, value, at) in rows)
            {
                var shown = (byte)(255 * Math.Clamp((time - at) / .4, 0, 1));
                using var rule = new SKPaint { Color = new SKColor(0x2b, 0x30, 0x3a, shown), StrokeWidth = 2 };
                using var muted = new SKPaint { IsAntialias = true, Color = new SKColor(0xa8, 0xb3, 0xc2, shown) };
                using var ink = new SKPaint { IsAntialias = true, Color = new SKColor(0xee, 0xf3, 0xf9, shown) };
                canvas.DrawText(label, 200, y, rowFont, muted);
                canvas.DrawText(value, 1400, y, SKTextAlign.Right, valueFont, ink);
                canvas.DrawLine(200, y + 42, 1400, y + 42, rule);
                y += 130;
            }
            canvas.Restore();
        }

        // ── 6. EQ 與回音 ────────────────────────────────────────────────
        private static async Task Eq(Recorder r, string poster)
        {
            await GoTab(r, "EQ 調整");
            await r.Say("上面這組管音樂,下面那組管麥克風,互不影響", "The top EQ is for music, the lower one for your mic", "兩組 EQ", "Two EQs");
            await r.Wait(2);

            var music = r.CardOf(r.Text("影片 / 音樂 EQ"));
            await r.Say("先按「微笑曲線」,套一條現成的", "Start with a preset: press Smile", "套用預設曲線", "Apply a preset");
            r.Look(860, 0, 170, r.Button("微笑曲線"));
            await r.Click(r.Button("微笑曲線"));
            await r.Wait(1.4);

            await r.Say("上下拖推桿微調,曲線會跟著變", "Drag a fader to adjust. The curve follows", "拖動推桿", "Drag a fader");
            var faders = music.GetVisualDescendants().OfType<Slider>().ToList();
            r.Look(860, 60, -30, faders[1], faders[6]);
            await r.Drag(faders[2], 6);
            await r.Wait(.5);
            r.Poster(poster);
            await r.Drag(faders[5], 2.5);
            await r.Wait(.4);

            await r.Say("麥克風那組可以套「人聲」,咬字會更清楚", "For your mic, the Vocal preset makes words clearer", "麥克風 EQ", "Microphone EQ");
            r.LookWide();
            var mic = r.CardOf(r.Text("麥克風 EQ"));
            await r.ScrollTo(mic, .04);
            r.Look(860, 0, 170, r.Button("人聲", 1));
            await r.Click(r.Button("人聲", 1));
            await r.Wait(1.2);

            await r.Say("回音在「卡拉 OK」的麥克風欄,勾起來就有", "Echo is on the Karaoke tab, under Microphone. Tick to turn it on", "開啟回音", "Turn on echo");
            await GoTab(r, "卡拉 OK");
            var echo = r.Check("回音(ECHO)");
            r.Look(760, 0, 20, r.PanelOf(echo));
            await r.Tick(echo);
            await r.Wait(.6);

            await r.Say("「回音量」是混進去多少,「回音時間」是間隔多久", "Echo level sets how much you hear, Delay sets the gap", "調整回音", "Shape the echo");
            await r.Drag(r.SliderOf("回音量"), 40, 1.2);
            await r.Drag(r.SliderOf("回音時間"), 320, 1.2);
            await r.Wait(.4);
        }

        // ── 7. 延遲 ─────────────────────────────────────────────────────
        private static async Task Latency(Recorder r, string poster)
        {
            await GoTab(r, "其他設定");
            var status = r.CardOf(r.Text("耳返延遲"));
            var reading = r.Text("耳返延遲");
            await r.Say("先看「耳返延遲」:超過 30 ms 唱起來會卡卡的", "Check Monitor latency. Above 30 ms gets in the way of singing",
                        "看目前延遲", "Check the latency");
            r.Look(760, status);
            await r.MoveTo(reading, .3, 1.3);
            await r.Wait(2);

            await r.Say("往下捲到「低延遲」,勾「WASAPI 獨佔模式」", "Scroll to Low latency and tick WASAPI exclusive mode", "獨佔模式", "Exclusive mode");
            r.LookWide(.8);
            var exclusive = r.Check("WASAPI 獨佔模式");
            var card = r.CardOf(exclusive);
            await r.ScrollTo(card, .42);
            r.Look(760, card);
            await r.Tick(exclusive);
            await r.Wait(.8);

            await r.Say("這台示範電腦從 51.5 ms 降到 13.2 ms", "On this demo setup it drops from 51.5 ms to 13.2 ms");
            r.LookWide(.8);
            await r.ScrollTo(status, 0);
            r.Look(760, status);
            await r.MoveTo(reading, .3, 1.3);
            await r.Wait(1.4);
            r.Poster(poster);
            await r.Say("代價:其他程式會沒聲音,包括 Discord 對方的語音", "The catch: other apps go silent, including voices in Discord");
            await r.Wait(1);

            await r.Say("緩衝越小延遲越低,但太小會掉幀、爆音", "Smaller buffers cut latency, but too small will crackle", "緩衝大小", "Buffer size");
            r.LookWide(.8);
            await r.ScrollTo(card, .42);
            r.Look(760, card);
            await r.Choose(r.Combo(r.Vm.BlockSizes), 1, .8);
            await r.Wait(1);

            await r.Say("不確定就按「開始自動調校」,約半分鐘(這裡縮短了)", "Not sure? Press Start auto-tune. It takes about 30 seconds (shortened here)", "自動調校", "Auto-tune");
            await r.Click(r.Button("開始自動調校"));
            await r.Wait(4.6);
            r.Look(760, card);
            await r.Wait(1.6);

            await r.Say("獨佔和緩衝會自動記住", "Exclusive mode and buffer size are remembered", "儲存設定", "Save settings");
            r.LookWide(.8);
            await r.ScrollTo(status, 0);
            await r.Wait(.4);
            await r.Say("其他調整要按「儲存目前設定」,下次才會載回", "For everything else, press Save current settings");
            r.Look(760, status);
            await r.Click(r.Button("儲存目前設定"));
            r.LookWide();
            await r.Wait(.6);
        }

        // ── 靜態截圖 ────────────────────────────────────────────────────
        public static async Task Shots(Recorder r, DemoData demo, Func<string, string> path)
        {
            var vm = r.Vm;
            vm.SourceInput = demo.Query;
            r.Engine.EmitSearch(demo.Query);
            await r.Settle(.5);
            foreach (var i in new[] { 0, 3, 4, 5 }) vm.AddToPlaylistCommand.Execute(vm.SearchResults[i]);
            vm.PlayItemCommand.Execute(vm.Playlist[0]);
            await r.Settle(4.5);
            vm.SourceInput = demo.Query;
            r.Engine.Position = 15;
            await r.Settle(1.4);

            foreach (var (name, tab) in new[] { ("search", "點歌與歌詞"), ("karaoke", "卡拉 OK"),
                                                ("eq", "EQ 調整"), ("settings", "其他設定") })
            {
                r.Tab(tab).IsSelected = true;
                await r.Settle(1.2);
                r.Screenshot(path(name));
            }
        }
    }
}
