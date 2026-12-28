using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KTISV.Services
{
    /// <summary>
    /// 前端自己的小設定檔(引擎的 settings.json 存的是音訊參數,
    /// 這裡存的是介面狀態,例如首次啟動精靈有沒有被略過)。
    /// </summary>
    public sealed class UiSettings
    {
        [JsonPropertyName("setup_completed")]
        public bool SetupCompleted { get; set; }

        /// <summary>使用者按過「先略過」—— 之後不再自動彈出精靈。</summary>
        [JsonPropertyName("setup_skipped")]
        public bool SetupSkipped { get; set; }

        /// <summary>介面語言代碼,清單見 <see cref="Localization"/>。</summary>
        [JsonPropertyName("language")]
        public string Language { get; set; } = "zh-Hant";

        /// <summary>WASAPI 獨佔模式。</summary>
        [JsonPropertyName("exclusive_mode")]
        public bool ExclusiveMode { get; set; }

        /// <summary>
        /// 音訊 block 大小(取樣)。低延遲設定是使用者在自己機器上調出來的,
        /// 不記住的話每次重開都要重調一遍。
        /// </summary>
        [JsonPropertyName("blocksize")]
        public int BlockSize { get; set; } = 128;

        // ── 外觀(索引值,意義見 Services/AppTheme.cs 與設定頁)──────────
        /// <summary>0 跟隨系統、1 深色、2 淺色。</summary>
        [JsonPropertyName("theme")]
        public int Theme { get; set; } = 1;

        [JsonPropertyName("tone")]
        public int Tone { get; set; } = AppTheme.AuroraTone;

        [JsonPropertyName("accent")]
        public int Accent { get; set; } = 1;

        [JsonPropertyName("corners")]
        public int Corners { get; set; } = 1;

        [JsonPropertyName("density")]
        public int Density { get; set; } = 1;

        [JsonPropertyName("ui_scale")]
        public int Scale { get; set; } = 1;

        /// <summary>背景流動與過場動畫。</summary>
        [JsonPropertyName("motion")]
        public bool Motion { get; set; } = true;

        // ── 初始設定 / YouTube ─────────────────────────────────────────
        /// <summary>走完(或略過)過哪一版的初始設定。比目前版本小就再顯示一次。</summary>
        [JsonPropertyName("onboarding")]
        public int Onboarding { get; set; }

        [JsonPropertyName("video_enabled")]
        public bool VideoEnabled { get; set; } = true;

        /// <summary>0=360p、1=480p、2=720p。</summary>
        [JsonPropertyName("video_quality")]
        public int VideoQuality { get; set; } = 1;

        /// <summary>借用哪個瀏覽器的登入狀態;空字串 = 不使用。</summary>
        [JsonPropertyName("cookie_browser")]
        public string CookieBrowser { get; set; } = "";

        /// <summary>外觀改版的版本。舊設定檔沒有這一欄,讀到時換成新的預設配色一次。</summary>
        [JsonPropertyName("look")]
        public int Look { get; set; }

        private const int CurrentLook = 1;

        private UiSettings Upgrade()
        {
            if (Look >= CurrentLook) return this;
            Look = CurrentLook;
            Tone = AppTheme.AuroraTone;
            Accent = 1;
            return this;
        }

        private static string FilePath
        {
            get
            {
                return Path.Combine(AppPaths.DataDirectory, "ui-settings.json");
            }
        }

        public static UiSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var json = File.ReadAllText(FilePath);
                    return (JsonSerializer.Deserialize<UiSettings>(json) ?? new UiSettings()).Upgrade();
                }
                return new UiSettings { Language = Localization.FromSystem() }.Upgrade();
            }
            catch (Exception)
            {
                // 設定檔壞了就當作全新安裝,不值得打斷啟動
            }
            return new UiSettings().Upgrade();
        }

        public void Save()
        {
            try
            {
                var json = JsonSerializer.Serialize(this,
                    new JsonSerializerOptions { WriteIndented = true });
                // 先寫暫存檔再換名:寫到一半被關掉時不會留下半截的設定檔
                var path = FilePath;
                var temp = path + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception)
            {
                // 存不起來只影響「下次還會再問一次」,不是致命問題
            }
        }
    }
}
