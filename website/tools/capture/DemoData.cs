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
    public sealed class DemoData(string language)
    {
        private static readonly string[] Order = ["zh", "en", "zh-hans", "ja", "ko", "es"];
        private readonly int _index = Array.IndexOf(Order, language);

        /// <summary>照 Order 的順序列出每種語言的寫法。</summary>
        private string P(params string[] texts) => texts[_index];

        public string Query => P("夜班公車的窗", "night bus window", "夜班公交的窗", "夜行バスの窓", "심야 버스의 창", "ventana del bus nocturno");
        public string PastedUrl => "https://www.youtube.com/watch?v=ktisv-demo";

        public Song[] Songs =>
        [
            new("https://www.youtube.com/watch?v=demo-1", P("夜班公車的窗", "Night Bus Window", "夜班公交的窗", "夜行バスの窓", "심야 버스의 창", "Ventana del bus nocturno"), P("示範樂團", "Demo Band", "示范乐队", "デモバンド", "데모 밴드", "Banda Demo"), 222, 128_000),
            new("https://www.youtube.com/watch?v=demo-2", P("夜班公車的窗(練團室版)", "Night Bus Window (Rehearsal Room)", "夜班公交的窗(排练室版)", "夜行バスの窓(スタジオ版)", "심야 버스의 창(연습실 버전)", "Ventana del bus nocturno (ensayo)"), P("示範樂團", "Demo Band", "示范乐队", "デモバンド", "데모 밴드", "Banda Demo"), 241, 36_500),
            new("https://www.youtube.com/watch?v=demo-3", P("夜班公車的窗|鋼琴版", "Night Bus Window | Piano", "夜班公交的窗|钢琴版", "夜行バスの窓|ピアノ版", "심야 버스의 창 | 피아노", "Ventana del bus nocturno | Piano"), P("示範琴房", "Demo Piano Room", "示范琴房", "デモピアノ室", "데모 피아노실", "Sala de Piano Demo"), 208, 15_200),
            new("https://www.youtube.com/watch?v=demo-4", P("把月亮調小聲", "Turn Down the Moon", "把月亮调小声", "月の音量を下げて", "달의 볼륨을 낮춰", "Bájale el volumen a la luna"), P("示範樂團", "Demo Band", "示范乐队", "デモバンド", "데모 밴드", "Banda Demo"), 195, 84_000),
            new("https://www.youtube.com/watch?v=demo-5", P("第三杯熱可可", "Third Hot Cocoa", "第三杯热可可", "三杯目のココア", "세 번째 코코아", "El tercer chocolate"), P("示範二重唱", "Demo Duo", "示范二重唱", "デモデュオ", "데모 듀오", "Dúo Demo"), 176, 22_300),
            new("https://www.youtube.com/watch?v=demo-6", P("雨停在九樓", "Rain Stops at the Ninth Floor", "雨停在九楼", "九階で止んだ雨", "9층에서 멈춘 비", "La lluvia para en el noveno"), P("示範樂團", "Demo Band", "示范乐队", "デモバンド", "데모 밴드", "Banda Demo"), 254, 47_800),
        ];

        public Song Pasted => new(PastedUrl, P("把月亮調小聲", "Turn Down the Moon", "把月亮调小声", "月の音量を下げて", "달의 볼륨을 낮춰", "Bájale el volumen a la luna"), P("示範樂團", "Demo Band", "示范乐队", "デモバンド", "데모 밴드", "Banda Demo"), 195, 84_000);

        public string LyricLanguage => P("zh-TW", "en", "zh-CN", "ja", "ko", "es");
        public object[] LyricLanguages =>
        [
            new { code = language == "en" ? "zh-TW" : LyricLanguage,
                  label = P("中文(台灣)", "中文(台灣)", "中文(中國)", "日文", "韓文", "西班牙文"), auto = false },
            new { code = "en", label = "英文", auto = false },
        ];

        public const double FirstLine = 1.0, LineSeconds = 2.4;

        private string[] LyricText => language switch
        {
            "en" =>
            [
                "One lamp awake on the last bus home", "Yesterday's fingerprints on the glass",
                "I fold up the words I meant to say", "And pocket them for the next stop's breeze",
                "The driver hums a song without a name", "The red light lets me catch my breath",
                "If you happen to be up as well", "Sing with me to the end of the line",
                "Oh, night bus window", "Holding all the city's light",
                "We sing out loud, as quiet as we can", "And teach the silence how to clap",
            ],
            "zh-hans" =>
            [
                "末班公交亮着一盏灯", "玻璃上有昨天的指纹",
                "我把想说的话折得很轻", "放进口袋等下一站的风",
                "司机哼着没有名字的歌", "路口的红灯替我换气",
                "如果你也刚好还醒着", "就陪我唱到终点再回去",
                "夜班公交的窗", "装得下整座城市的光",
                "我们小声地大声唱", "让安静也学会鼓掌",
            ],
            "ja" =>
            [
                "最終バスに灯りがひとつ", "窓には昨日の指のあと",
                "言えないことばを軽くたたんで", "次の停留所の風を待つ",
                "運転手さんの名もない鼻歌", "赤信号でひと息ついて",
                "もしもあなたも起きているなら", "終点までは一緒に歌おう",
                "夜行バスの窓", "街の明かりをぜんぶ乗せて",
                "小さな声で大きく歌えば", "静けさも手をたたくだろう",
            ],
            "ko" =>
            [
                "막차에 불빛 하나 켜져 있고", "유리창엔 어제의 손자국",
                "하고픈 말을 가볍게 접어", "다음 정류장 바람을 기다려",
                "기사님은 이름 없는 노래를", "빨간불에 나는 숨을 고르고",
                "혹시 너도 아직 깨어 있다면", "종점까지 함께 불러 줘",
                "심야 버스의 창", "온 도시의 빛을 담고서",
                "작은 소리로 크게 노래하면", "고요함도 박수를 배우겠지",
            ],
            "es" =>
            [
                "Queda una luz en el último bus", "Huellas de ayer sobre el cristal",
                "Doblo despacio lo que no dije", "Lo guardo hasta la próxima parada",
                "Tararea el chófer algo sin nombre", "El semáforo en rojo me da aire",
                "Si tú también sigues despierto", "Canta conmigo hasta el final",
                "Ventana del bus nocturno", "Cabe la luz de la ciudad",
                "Cantamos fuerte en voz bajita", "Y hasta el silencio aplaudirá",
            ],
            _ =>
            [
                "末班公車亮著一盞燈", "玻璃上有昨天的指紋",
                "我把想說的話折得很輕", "放進口袋等下一站的風",
                "司機哼著沒有名字的歌", "路口的紅燈替我換氣",
                "如果你也剛好還醒著", "就陪我唱到終點再回去",
                "夜班公車的窗", "裝得下整座城市的光",
                "我們小聲地大聲唱", "讓安靜也學會鼓掌",
            ],
        };

        public object[] Lyrics => [.. Enumerable.Range(0, 60).Select(i =>
            (object)new { time = FirstLine + i * LineSeconds, text = LyricText[i % LyricText.Length] })];

        // ── 裝置 ────────────────────────────────────────────────────────
        public const int Speakers = 3, Headphones = 4, VirtualMic = 5, Webcam = 11, Microphone = 12;
        private const string Wasapi = "Windows WASAPI";

        private static object Device(int index, string name, bool isDefault = false, bool isVirtual = false) =>
            new { index, name, hostapi = isVirtual ? "KTISV" : Wasapi, channels = 2, samplerate = 48000, @virtual = isVirtual, @default = isDefault };

        public object Devices(bool hasVirtualMic)
        {
            var outputs = new List<object>
            {
                Device(Speakers, P("喇叭 (示範筆電)", "Speakers (Demo Laptop)", "扬声器 (示范笔记本)", "スピーカー (デモ用ノート PC)", "스피커 (데모 노트북)", "Altavoces (portátil demo)"), isDefault: true),
                Device(Headphones, P("耳機 (示範音效介面)", "Headphones (Demo Audio Interface)", "耳机 (示范声卡)", "ヘッドホン (デモ用オーディオ IF)", "헤드폰 (데모 오디오 인터페이스)", "Auriculares (interfaz demo)")),
            };
            var inputs = new List<object>
            {
                Device(Webcam, P("麥克風 (示範視訊鏡頭)", "Microphone (Demo Webcam)", "麦克风 (示范摄像头)", "マイク (デモ用ウェブカメラ)", "마이크 (데모 웹캠)", "Micrófono (cámara demo)"), isDefault: true),
                Device(Microphone, P("麥克風 (示範音效介面)", "Microphone (Demo Audio Interface)", "麦克风 (示范声卡)", "マイク (デモ用オーディオ IF)", "마이크 (데모 오디오 인터페이스)", "Micrófono (interfaz demo)")),
            };
            if (hasVirtualMic) outputs.Insert(0, Device(VirtualMic, "KTISV Virtual Mic", isVirtual: true));
            return new
            {
                inputs, outputs,
                has_virtual_output = hasVirtualMic, has_virtual_input = hasVirtualMic,
                virtual_families = hasVirtualMic ? new[] { "KTISV Virtual Devices" } : [],
                suggested_virtual = hasVirtualMic ? VirtualMic : (int?)null,
            };
        }
    }
}
