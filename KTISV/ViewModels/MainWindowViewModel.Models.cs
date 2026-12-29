using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using L = KTISV.Services.Localization;

namespace KTISV.ViewModels
{
    /// <summary>「分離模型」分頁上的一個選項。自訓模型給 <see cref="Path"/>,Demucs 系給 <see cref="DemucsModel"/>。</summary>
    public sealed record ModelChoice(
        string Title, string Description, string Detail,
        string? Path, string? DemucsModel, bool IsAvailable, bool IsCurrent)
    {
        public bool CanUse => IsAvailable && !IsCurrent;
    }

    public sealed partial class MainWindowViewModel
    {
        public ObservableCollection<ModelChoice> ModelChoices { get; } = [];

        /// <summary>分數是 MUSDB18-HQ test 50 首整首歌的伴奏 SI-SDR 中位數(dB,越高越好)。</summary>
        private static (string Title, string Description, string Detail) DescribeCustomModel(string name, double mb)
        {
            var size = L.F("2,530 萬參數 · {0:0} MB · 有顯卡時最快", mb);
            return name switch
            {
                "ktisv-roformer" => (L.T("自訓模型 · 第四輪(預設)"),
                    L.T("人聲殘留更少,副歌和聲與疊唱也更乾淨。伴奏分數 14.1。僅限非商業使用。"), size),
                "ktisv-roformer-round1" => (L.T("自訓模型 · 第一輪"),
                    L.T("泛化微調版。伴奏分數 13.7。僅限非商業使用。"), size),
                "ktisv-roformer-original" => (L.T("自訓模型 · 舊版"),
                    L.T("更新前內建的版本。伴奏分數 9.9;中文清唱合成的分數略高於新版。僅限非商業使用。"), size),
                "ktisv-roformer-zh" => (L.T("自訓模型 · 中文版"),
                    L.T("中文資料微調的版本,沒有用同一套歌量過分數。僅限非商業使用。"), size),
                _ => (name, L.T("模型資料夾裡的其他自訓模型。"), L.F("{0:0} MB", mb)),
            };
        }

        [RelayCommand]
        private async Task RefreshModelChoicesAsync()
        {
            if (!IsConnected) return;   // 還沒連上:InitializeAsync 連上後會再讀一次
            try
            {
                var custom = await _client.CallAsync("list_custom_models");
                var status = await _client.CallAsync("get_status");
                var melband = await _client.CallAsync("melband_status");

                var engine = status.TryGetProperty("separation_engine", out var e) ? e.GetString() : "";
                var demucsModel = status.TryGetProperty("demucs_model", out var dm) ? dm.GetString() : "";
                var selected = custom.TryGetProperty("selected", out var sel) ? sel.GetString() ?? "" : "";

                ModelChoices.Clear();
                if (custom.TryGetProperty("models", out var models))
                {
                    var first = true;
                    foreach (var model in models.EnumerateArray())
                    {
                        var path = model.GetProperty("path").GetString() ?? "";
                        var (title, description, detail) = DescribeCustomModel(
                            model.GetProperty("name").GetString() ?? "",
                            model.GetProperty("bytes").GetDouble() / 1048576.0);
                        // 引擎沒指定模型時用的是清單第一個
                        var current = engine == "custom" && (selected.Length == 0 ? first : path == selected);
                        ModelChoices.Add(new ModelChoice(title, description, detail, path, null, true, current));
                        first = false;
                    }
                }

                ModelChoices.Add(new ModelChoice(
                    L.T("Demucs htdemucs"),
                    L.T("常見的開源模型。伴奏分數 15.3,比自訓模型好,但用 CPU 跑,每首要幾分鐘。"),
                    L.T("4,200 萬參數 · 離線處理"),
                    null, "htdemucs", true, engine == "demucs" && demucsModel == "htdemucs"));

                var ok = melband.TryGetProperty("available", out var a) && a.GetBoolean();
                var reason = melband.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "";
                ModelChoices.Add(new ModelChoice(
                    L.T("大型 Mel-Band RoFormer"),
                    L.T("這裡面分離最乾淨(伴奏分數 18.5),但只用 CPU、非常慢:4 分鐘的歌約 25 分鐘,筆電會發熱。"),
                    ok ? L.T("2.28 億參數 · 離線處理") : L.FromEngine(reason),
                    null, "melband_roformer", ok, engine == "demucs" && demucsModel == "melband_roformer"));
            }
            catch (Exception ex)
            {
                ModelChoices.Clear();
                ModelChoices.Add(new ModelChoice(L.F("偵測失敗: {0}", ex.Message), "", "", null, null, false, false));
            }
        }

        [RelayCommand]
        private async Task UseModelAsync(ModelChoice? choice)
        {
            if (choice is null || !choice.CanUse) return;
            var custom = choice.Path is not null;
            var ok = custom
                ? await SafeCallAsync("set_custom_model", new { path = choice.Path })
                  && await SafeCallAsync("set_separation_engine", new { mode = "custom" })
                : await SafeCallAsync("set_separation_engine", new { mode = "demucs", model = choice.DemucsModel });
            if (ok)
            {
                // 只更新畫面:指令已經送過了,不要讓屬性變更再送一次
                _suppressPush = true;
                try { SeparationEngineIndex = custom ? 2 : 1; }
                finally { _suppressPush = false; }
                if (custom) await RefreshCustomModelsAsync();
                NeedsReload = DurationSeconds > 0;
            }
            await RefreshModelChoicesAsync();
        }
    }
}
