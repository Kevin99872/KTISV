using System;
using System.Collections.Generic;
using System.Linq;

namespace KTISV.Capture
{
    public sealed record Song(string Url, string Title, string Uploader, double Seconds, long Views)
    {
        public string DurationText => $"{(int)Seconds / 60}:{(int)Seconds % 60:00}";
    }

    /// <summary>示範資料。歌名、歌手、歌詞、裝置名全部是虛構的,不對應任何真實作品。</summary>
    public sealed class DemoData(bool english)
    {
        private string P(string zh, string en) => english ? en : zh;

        public string Query => P("夜班公車的窗", "night bus window");
        public string PastedUrl => "https://www.youtube.com/watch?v=ktisv-demo";

        public Song[] Songs =>
        [
            new("https://www.youtube.com/watch?v=demo-1", P("夜班公車的窗", "Night Bus Window"), P("示範樂團", "Demo Band"), 222, 128_000),
            new("https://www.youtube.com/watch?v=demo-2", P("夜班公車的窗(練團室版)", "Night Bus Window (Rehearsal Room)"), P("示範樂團", "Demo Band"), 241, 36_500),
            new("https://www.youtube.com/watch?v=demo-3", P("夜班公車的窗|鋼琴版", "Night Bus Window | Piano"), P("示範琴房", "Demo Piano Room"), 208, 15_200),
            new("https://www.youtube.com/watch?v=demo-4", P("把月亮調小聲", "Turn Down the Moon"), P("示範樂團", "Demo Band"), 195, 84_000),
            new("https://www.youtube.com/watch?v=demo-5", P("第三杯熱可可", "Third Hot Cocoa"), P("示範二重唱", "Demo Duo"), 176, 22_300),
            new("https://www.youtube.com/watch?v=demo-6", P("雨停在九樓", "Rain Stops at the Ninth Floor"), P("示範樂團", "Demo Band"), 254, 47_800),
        ];

        public Song Pasted => new(PastedUrl, P("把月亮調小聲", "Turn Down the Moon"), P("示範樂團", "Demo Band"), 195, 84_000);

        public string LyricLanguage => english ? "en" : "zh-TW";
        public object[] LyricLanguages =>
        [
            new { code = "zh-TW", label = "中文(台灣)", auto = false },
            new { code = "en", label = "英文", auto = false },
        ];

        public const double FirstLine = 1.0, LineSeconds = 2.4;

        private string[] LyricText => english
            ?
            [
                "One lamp awake on the last bus home", "Yesterday's fingerprints on the glass",
                "I fold up the words I meant to say", "And pocket them for the next stop's breeze",
                "The driver hums a song without a name", "The red light lets me catch my breath",
                "If you happen to be up as well", "Sing with me to the end of the line",
                "Oh, night bus window", "Holding all the city's light",
                "We sing out loud, as quiet as we can", "And teach the silence how to clap",
            ]
            :
            [
                "末班公車亮著一盞燈", "玻璃上有昨天的指紋",
                "我把想說的話折得很輕", "放進口袋等下一站的風",
                "司機哼著沒有名字的歌", "路口的紅燈替我換氣",
                "如果你也剛好還醒著", "就陪我唱到終點再回去",
                "夜班公車的窗", "裝得下整座城市的光",
                "我們小聲地大聲唱", "讓安靜也學會鼓掌",
            ];

        public object[] Lyrics => [.. Enumerable.Range(0, 60).Select(i =>
            (object)new { time = FirstLine + i * LineSeconds, text = LyricText[i % LyricText.Length] })];

        // ── 裝置 ────────────────────────────────────────────────────────
        public const int Speakers = 3, Headphones = 4, Cable = 5, Webcam = 11, Microphone = 12, CableOut = 13;
        private const string Wasapi = "Windows WASAPI";

        private static object Device(int index, string name, bool isDefault = false, bool isVirtual = false) =>
            new { index, name, hostapi = Wasapi, channels = 2, samplerate = 48000, @virtual = isVirtual, @default = isDefault };

        public object Devices(bool hasCable)
        {
            var outputs = new List<object>
            {
                Device(Speakers, P("喇叭 (示範筆電)", "Speakers (Demo Laptop)"), isDefault: true),
                Device(Headphones, P("耳機 (示範音效介面)", "Headphones (Demo Audio Interface)")),
            };
            var inputs = new List<object>
            {
                Device(Webcam, P("麥克風 (示範視訊鏡頭)", "Microphone (Demo Webcam)"), isDefault: true),
                Device(Microphone, P("麥克風 (示範音效介面)", "Microphone (Demo Audio Interface)")),
            };
            if (hasCable)
            {
                outputs.Insert(0, Device(Cable, "CABLE Input (VB-Audio Virtual Cable)", isVirtual: true));
                inputs.Insert(0, Device(CableOut, "CABLE Output (VB-Audio Virtual Cable)", isVirtual: true));
            }
            return new
            {
                inputs, outputs,
                has_virtual_output = hasCable, has_virtual_input = hasCable,
                virtual_families = hasCable ? new[] { "VB-CABLE" } : [],
                suggested_virtual = hasCable ? Cable : (int?)null,
            };
        }
    }
}
