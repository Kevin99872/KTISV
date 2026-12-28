using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KTISV.Models;
using KTISV.Services;
using L = KTISV.Services.Localization;

namespace KTISV.ViewModels
{
    public sealed partial class MainWindowViewModel : ViewModelBase, IAsyncDisposable, IEqBridge
    {
        private readonly IEngineHost _host = Platform.CreateHost();
        private IEngineChannel _client = new DisconnectedChannel();
        private ParameterSender? _sender;

        /// <summary>從引擎回填狀態時抑制「屬性變更 → 送指令」的回授。</summary>
        private bool _suppressPush;
        private bool _userIsSeeking;

        public MainWindowViewModel()
        {
            // 歌詞語言換了就重新抓一次。VM 自己不講 IPC,所以由這裡轉手。
            Lyrics.LanguageChanged = code =>
            {
                if (_suppressPush) return;
                Lyrics.IsWorking = true;
                Lyrics.Status = L.T("換語言,重新尋找歌詞…");
                _client.Post("set_lyrics_options", new { language = code });
            };

            MusicEq = new EqViewModel("music", "影片 / 音樂 EQ", DefaultEqBands(), this);
            MicEq = new EqViewModel("mic", "麥克風 EQ", DefaultEqBands(), this);
            _host.DiagnosticReceived += line => Dispatcher.UIThread.Post(() => AppendLog(line));

            // 上次選的介面語言。切換時有存進 ui-settings.json,但啟動時從來沒讀回來,
            // 所以每次重開都退回繁體中文。抑制回授:這只是還原,不是使用者剛改的。
            _suppressPush = true;
            try
            {
                LanguageIndex = Localization.IndexOf(_uiSettings.Language);
            }
            finally
            {
                _suppressPush = false;
            }
            Localization.LanguageChanged += RefreshLanguage;
            BeginOnboardingIfNeeded();
        }

        public string EngineVersionLabel => L.F("引擎 {0}", EngineVersion);

        partial void OnEngineVersionChanged(string value)
            => OnPropertyChanged(nameof(EngineVersionLabel));

        /// <summary>
        /// 切換語言後把 ViewModel 這一側的文字換掉。XAML 裡寫死的字由
        /// <c>{l:Tr}</c> 自己更新,這裡處理的是程式組出來的那些。
        /// </summary>
        private void RefreshLanguage()
        {
            var wasSuppressed = _suppressPush;
            _suppressPush = true;
            try
            {
                Relabel(SeparationEngines, SeparationEngineNames(),
                        SeparationEngineIndex, v => SeparationEngineIndex = v,
                        nameof(SeparationEngineIndex));
                Relabel(SeparatorQualities, SeparatorQualityNames(),
                        SeparatorQualityIndex, v => SeparatorQualityIndex = v,
                        nameof(SeparatorQualityIndex));
                Relabel(BlockSizes, BlockSizeNames(),
                        BlockSizeIndex, v => BlockSizeIndex = v, nameof(BlockSizeIndex));
                Relabel(HumOptions, HumOptionNames(),
                        MicHumIndex, v => MicHumIndex = v, nameof(MicHumIndex));
                Relabel(CustomRefineModes, CustomRefineNames(),
                        CustomRefineIndex, v => CustomRefineIndex = v, nameof(CustomRefineIndex));
                RelabelDevices();
                RelabelAppearance();
                RelabelOnboarding();

                StatusText = L.Retranslate(StatusText);
                TrackTitle = L.Retranslate(TrackTitle);
                DemucsStatus = L.Retranslate(DemucsStatus);
                CustomModelStatus = L.Retranslate(CustomModelStatus);
                TuneStatus = L.Retranslate(TuneStatus);
                CalibrationStatus = L.Retranslate(CalibrationStatus);
                SetupMessage = L.Retranslate(SetupMessage);
                EngineProblem = L.Retranslate(EngineProblem);

                MusicEq.RefreshLanguage();
                MicEq.RefreshLanguage();
                Lyrics.RefreshLanguage();

                // 空字串 = 全部屬性都變了:歌單摘要、方向說明這些計算屬性一次更新
                OnPropertyChanged(string.Empty);
            }
            finally
            {
                _suppressPush = wasSuppressed;
            }

            // 帶數字的即時文字(延遲、建議值)靠下一次狀態推送換掉;
            // 沒連線就沒有推送,也沒有那些文字
            if (IsConnected) _ = RefreshLiveTextAsync();
        }

        private async Task RefreshLiveTextAsync()
        {
            try { ApplyStatus(await _client.CallAsync("get_status")); }
            catch (Exception ex) { AppendLog($"get_status: {ex.Message}"); }
        }

        /// <summary>
        /// 換掉下拉選單的文字。替換項目時 ComboBox 會丟掉選取(甚至把 -1 寫回來),
        /// 所以換完要把索引設回去並再通知一次。呼叫端必須已經抑制推送。
        /// </summary>
        private void Relabel(ObservableCollection<string> items, string[] names,
                             int selected, Action<int> select, string property)
        {
            for (var i = 0; i < items.Count && i < names.Length; i++) items[i] = names[i];
            select(selected);
            OnPropertyChanged(property);
        }

        /// <summary>「(不使用)」那一項的文字不會自己更新,拿掉再放回去。</summary>
        private void RelabelDevices()
        {
            var headphone = HeadphoneDevice;
            var virtualOut = VirtualDevice;
            var mic = MicDevice;
            foreach (var list in new[] { OutputDevices, InputDevices })
            {
                if (list.Count == 0 || list[0].Index >= 0) continue;
                list.RemoveAt(0);
                list.Insert(0, AudioDevice.None);
            }
            HeadphoneDevice = headphone;
            VirtualDevice = virtualOut;
            MicDevice = mic;
            OnPropertyChanged(nameof(HeadphoneDevice));
            OnPropertyChanged(nameof(VirtualDevice));
            OnPropertyChanged(nameof(MicDevice));
        }

        private static readonly double[] EqFrequencies =
            [31.25, 62.5, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

        /// <summary>
        /// 連上引擎之前先擺出來的預設配置,連上之後會被 eq_info 的真實內容取代。
        /// 兩端是 shelf,Q 在那裡代表轉折斜率而不是頻寬,所以用比較平緩的值。
        /// </summary>
        private static EqBandSpec[] DefaultEqBands() =>
            [.. EqFrequencies.Select((hz, i) => new EqBandSpec(
                hz, 0, i == 0 || i == EqFrequencies.Length - 1 ? 0.7 : 1.41))];

        // ── 電平表 ──────────────────────────────────────────────────────
        public MeterViewModel MusicInMeter { get; } = new("音樂輸入");
        public MeterViewModel MusicOutMeter { get; } = new("音樂");
        public MeterViewModel MicInMeter { get; } = new("麥克風輸入");
        public MeterViewModel MicOutMeter { get; } = new("麥克風");
        public MeterViewModel HeadphoneMeter { get; } = new("耳機輸出");
        public MeterViewModel VirtualMeter { get; } = new("虛擬麥克風輸出");

        public EqViewModel MusicEq { get; }
        public EqViewModel MicEq { get; }

        // ── 連線 / 狀態 ─────────────────────────────────────────────────
        [ObservableProperty] private bool _isConnected;
        [ObservableProperty] private string _statusText = L.T("尚未連線");
        [ObservableProperty] private string _engineVersion = "";
        [ObservableProperty] private bool _isAudioRunning;
        [ObservableProperty] private bool _hasFfmpeg = true;
        [ObservableProperty] private string _diagnosticsText = "";

        public ObservableCollection<string> LogLines { get; } = [];

        /// <summary>引擎起不來或中途斷線時,畫面上方那條「下一步怎麼做」。空字串 = 不顯示。</summary>
        [ObservableProperty] private string _engineProblem = "";
        [ObservableProperty] private string _engineProblemDetail = "";
        [ObservableProperty] private bool _canRetryEngine;

        [RelayCommand]
        private Task RetryEngineAsync()
        {
            CanRetryEngine = false;
            EngineProblem = "";
            return InitializeAsync();
        }

        public string AudioButtonText => IsAudioRunning ? L.T("停止音訊") : L.T("啟動音訊");

        partial void OnIsAudioRunningChanged(bool value) => OnPropertyChanged(nameof(AudioButtonText));

        // ── 音源 ────────────────────────────────────────────────────────
        [ObservableProperty] private string _sourceInput = "";
        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private double _progress;
        [ObservableProperty] private string _progressStage = "";
        [ObservableProperty] private string _trackTitle = L.T("尚未載入音源");

        /// <summary>由 View 注入的檔案選擇器(需要視窗才能開對話框)。</summary>
        public Func<Task<string?>>? PickAudioFileAsync { get; set; }

        // ── 搜尋 ────────────────────────────────────────────────────────
        public ObservableCollection<SearchResult> SearchResults { get; } = [];

        [ObservableProperty] private bool _isSearching;
        [ObservableProperty] private string _searchHint = "";
        [ObservableProperty] private SearchResult? _selectedResult;

        public bool HasSearchResults => SearchResults.Count > 0;

        /// <summary>點選搜尋結果就直接載入播放。</summary>
        partial void OnSelectedResultChanged(SearchResult? value)
        {
            if (_suppressPush || value is null) return;
            PlayItem(value);
        }

        /// <summary>清單現在列的是本機留存的歌(沒在搜尋時的預設內容)。</summary>
        [ObservableProperty] private bool _isShowingLibrary;

        [RelayCommand]
        private async Task ClearSearch()
        {
            ResetResults();
            await ShowLibraryAsync();
        }

        private async Task ShowLibraryAsync()
        {
            if (!IsConnected || IsSearching || (SearchResults.Count > 0 && !IsShowingLibrary)) return;
            try
            {
                var result = await _client.CallAsync("library");
                // 等回覆的期間使用者可能已經開始搜尋了
                if (IsSearching || (SearchResults.Count > 0 && !IsShowingLibrary)) return;
                FillResults(result);
                IsShowingLibrary = true;
                SearchHint = SearchResults.Count > 0
                    ? L.F("本機留存的歌 {0} 首 —— 點一下就載入", SearchResults.Count)
                    : "";
            }
            catch (Exception ex)
            {
                AppendLog($"library: {ex.Message}");
            }
        }

        private void FillResults(JsonElement data)
        {
            _suppressPush = true;
            try
            {
                SearchResults.Clear();
                SelectedResult = null;
                if (data.TryGetProperty("results", out var results)
                    && results.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in results.EnumerateArray())
                    {
                        if (item.Deserialize<SearchResult>() is { } result)
                            SearchResults.Add(result);
                    }
                }
            }
            finally
            {
                _suppressPush = false;
            }
            OnPropertyChanged(nameof(HasSearchResults));
        }

        private void ResetResults()
        {
            IsShowingLibrary = false;
            SearchResults.Clear();
            SelectedResult = null;
            SearchHint = "";
            OnPropertyChanged(nameof(HasSearchResults));
        }

        // ── 歌詞 ────────────────────────────────────────────────────────
        public LyricsViewModel Lyrics { get; } = new();

        [RelayCommand]
        private async Task RefreshLyricsAsync()
        {
            Lyrics.Clear();
            Lyrics.IsWorking = true;
            Lyrics.Status = L.T("重新尋找歌詞…");
            if (!await SafeCallAsync("get_lyrics", new { refresh = true }))
            {
                Lyrics.IsWorking = false;
                Lyrics.Status = L.T("重新尋找失敗");
            }
        }

        // ── 歌單 ────────────────────────────────────────────────────────
        public ObservableCollection<SearchResult> Playlist { get; } = [];

        [ObservableProperty] private SearchResult? _currentTrack;
        [ObservableProperty] private bool _autoAdvance = true;

        public bool HasPlaylist => Playlist.Count > 0;

        /// <summary>
        /// 目前播放的歌是歌單裡的第幾首;不在歌單裡(例如直接點了搜尋結果)時是 -1。
        /// </summary>
        private int CurrentPlaylistIndex =>
            CurrentTrack is null ? -1 : Playlist.IndexOf(CurrentTrack);

        // 直接點搜尋結果播放時 CurrentTrack 不在歌單裡,IndexOf 是 -1 ——
        // 以前照樣 +1 印出來,就變成「正在播放第 0 首」。
        public string PlaylistSummary => Playlist.Count == 0
            ? Platform.Capabilities.IsMobile
                ? L.T("歌單是空的 —— 按「加入歌單…」選本機音訊檔")
                : L.T("歌單是空的 —— 從搜尋結果按「加入」")
            : L.F("{0} 首", Playlist.Count)
              + (CurrentPlaylistIndex < 0 ? "" : L.F("  ·  正在播放第 {0} 首", CurrentPlaylistIndex + 1));

        private void RaisePlaylistChanged()
        {
            OnPropertyChanged(nameof(HasPlaylist));
            OnPropertyChanged(nameof(PlaylistSummary));
        }

        partial void OnCurrentTrackChanged(SearchResult? value)
            => OnPropertyChanged(nameof(PlaylistSummary));

        [RelayCommand]
        private void AddToPlaylist(SearchResult? item)
        {
            if (item is null) return;
            // 同一首不重複加入 —— 以網址為識別
            if (Playlist.Any(t => t.Url == item.Url))
            {
                StatusText = L.F("「{0}」已在歌單中", item.Title);
                return;
            }
            Playlist.Add(item);
            RaisePlaylistChanged();
            StatusText = L.F("已加入歌單:{0}", item.Title);
        }

        [RelayCommand]
        private void AddAllResults()
        {
            var added = 0;
            foreach (var item in SearchResults)
            {
                if (Playlist.Any(t => t.Url == item.Url)) continue;
                Playlist.Add(item);
                added++;
            }
            RaisePlaylistChanged();
            StatusText = added > 0 ? L.F("已加入 {0} 首", added) : L.T("這些歌都已在歌單中");
        }

        [RelayCommand]
        private void RemoveFromPlaylist(SearchResult? item)
        {
            if (item is null) return;
            Playlist.Remove(item);
            if (ReferenceEquals(CurrentTrack, item)) CurrentTrack = null;
            RaisePlaylistChanged();
        }

        [RelayCommand]
        private void ClearPlaylist()
        {
            Playlist.Clear();
            CurrentTrack = null;
            RaisePlaylistChanged();
        }

        [RelayCommand]
        private void MoveUp(SearchResult? item)
        {
            if (item is null) return;
            var index = Playlist.IndexOf(item);
            if (index > 0) Playlist.Move(index, index - 1);
            RaisePlaylistChanged();
        }

        [RelayCommand]
        private void MoveDown(SearchResult? item)
        {
            if (item is null) return;
            var index = Playlist.IndexOf(item);
            if (index >= 0 && index < Playlist.Count - 1) Playlist.Move(index, index + 1);
            RaisePlaylistChanged();
        }

        // ── 手機版:本機檔案進歌單 ──────────────────────────────────────
        // 手機沒有搜尋,歌單只能從本機檔案來。挑檔與複製進暫存區是 View 的事
        // (需要系統的檔案選擇器),這裡只收結果:Url 是暫存區的路徑,
        // VideoId 是原始來源(用來認出同一首),已在歌單裡的會原封不動傳回來。

        public Func<Task<(IReadOnlyList<SearchResult> Items, int Failed)>>? PickPlaylistFilesAsync { get; set; }

        [RelayCommand]
        private async Task AddFilesToPlaylistAsync()
        {
            if (PickPlaylistFilesAsync is null) return;
            IReadOnlyList<SearchResult> items;
            int failed;
            try
            {
                (items, failed) = await PickPlaylistFilesAsync();
            }
            catch (Exception ex)
            {
                AppendLog(ex.Message);
                StatusText = ex.Message;
                return;
            }
            if (items.Count == 0 && failed == 0) return;

            var added = items.Where(item => !Playlist.Contains(item)).ToList();
            foreach (var item in added) Playlist.Add(item);
            RaisePlaylistChanged();
            StatusText = failed > 0 ? L.F("已加入 {0} 首,{1} 個檔案讀不到", added.Count, failed)
                : added.Count > 0 ? L.F("已加入 {0} 首", added.Count) : L.T("這些歌都已在歌單中");

            // 還沒載入任何歌時直接開始播,不必再點一次
            if (added.Count > 0 && CurrentTrack is null && DurationSeconds <= 0 && !IsBusy)
                PlayItem(added[0]);
        }

        /// <summary>直接播放歌單以外的檔案:播完不該接著跳歌單。</summary>
        public void LeavePlaylist() => CurrentTrack = null;

        /// <summary>播放歌單裡的指定曲目。</summary>
        [RelayCommand]
        private void PlayItem(SearchResult? item)
        {
            if (item is null) return;
            CurrentTrack = item;
            SourceInput = item.Url;
            TrackTitle = item.Title;
            _ = LoadUrlAsync(item.Url);
        }

        [RelayCommand]
        private void PlayNext() => Advance(1);

        [RelayCommand]
        private void PlayPrevious() => Advance(-1);

        private void Advance(int direction)
        {
            if (Playlist.Count == 0) return;
            var index = CurrentTrack is null ? -1 : Playlist.IndexOf(CurrentTrack);
            var next = index + direction;

            if (next < 0) next = Loop ? Playlist.Count - 1 : 0;
            else if (next >= Playlist.Count)
            {
                if (!Loop)
                {
                    StatusText = L.T("歌單已播完");
                    return;
                }
                next = 0;
            }
            PlayItem(Playlist[next]);
        }

        // ── 傳輸 ────────────────────────────────────────────────────────
        [ObservableProperty] private bool _isPlaying;
        [ObservableProperty] private double _positionSeconds;
        [ObservableProperty] private double _durationSeconds;
        [ObservableProperty] private bool _loop;

        /// <summary>音軌包絡(0–255),由引擎在載入時算好。沒載入時為 null。</summary>
        [ObservableProperty] private byte[]? _waveformPeaks;

        /// <summary>人聲分軌的包絡,與 <see cref="WaveformPeaks"/> 同刻度。只有分軌模式才有。</summary>
        [ObservableProperty] private byte[]? _waveformVocalPeaks;

        public string PositionText => FormatTime(PositionSeconds);
        public string DurationText => FormatTime(DurationSeconds);
        public string PlayPauseLabel => IsPlaying ? L.T("暫停") : L.T("播放");

        partial void OnPositionSecondsChanged(double value)
        {
            OnPropertyChanged(nameof(PositionText));
            if (!_suppressPush && _userIsSeeking)
                _client.Post("seek", new { position = value });
        }

        partial void OnDurationSecondsChanged(double value) => OnPropertyChanged(nameof(DurationText));
        partial void OnIsPlayingChanged(bool value) => OnPropertyChanged(nameof(PlayPauseLabel));

        partial void OnLoopChanged(bool value)
        {
            if (!_suppressPush) _client.Post("set_loop", new { value });
        }

        public void BeginSeek() => _userIsSeeking = true;

        public void EndSeek()
        {
            if (_userIsSeeking) _client.Post("seek", new { position = PositionSeconds });
            _userIsSeeking = false;
        }

        // ── 分離 ────────────────────────────────────────────────────────
        public ObservableCollection<string> SeparationEngines { get; } = [.. SeparationEngineNames()];

        private static string[] SeparationEngineNames() =>
            [L.T("即時中央消除(零延遲)"), L.T("Demucs 高品質(離線處理)"), L.T("自訓模型 · 只留樂器(離線處理)")];

        /// <summary>下拉選單索引 → 引擎的模式名稱。</summary>
        private static readonly string[] SeparationModes = ["realtime", "demucs", "custom"];

        [ObservableProperty] private int _separationEngineIndex;
        [ObservableProperty] private bool _removeVocals;
        [ObservableProperty] private bool _removeInstrumental;
        [ObservableProperty] private double _separationStrength = 100;
        [ObservableProperty] private double _separationLowCut = 180;
        [ObservableProperty] private double _separationHighCut = 9000;

        // ── 即時分離的演算法選擇 ────────────────────────────────────────
        public ObservableCollection<string> SeparatorQualities { get; } = [.. SeparatorQualityNames()];

        private static string[] SeparatorQualityNames() =>
            [L.T("品質優先(頻譜域逐格)"), L.T("低延遲(時域 mid/side)")];

        /// <summary>索引 0 = quality,索引 1 = fast。</summary>
        private static readonly string[] QualityKeys = ["quality", "fast"];

        [ObservableProperty] private int _separatorQualityIndex;
        [ObservableProperty] private double _separationSharpness = 2.0;
        [ObservableProperty] private string _separatorLatencyText = "";

        public bool IsSpectralSeparator => SeparatorQualityIndex == 0;

        public string SeparatorQualityHint => IsSpectralSeparator
            ? L.F("逐時頻格判斷置中程度,偏側樂器保留得更好。{0}", SeparatorLatencyText)
            : L.T("零延遲,但對整個中頻段做同一決策,偏側樂器會被削掉一些。");

        partial void OnSeparatorQualityIndexChanged(int value)
        {
            OnPropertyChanged(nameof(IsSpectralSeparator));
            OnPropertyChanged(nameof(SeparatorQualityHint));
            if (_suppressPush) return;
            var key = QualityKeys[Math.Clamp(value, 0, QualityKeys.Length - 1)];
            _ = SafeCallAsync("set_separator_quality", new { quality = key });
        }

        partial void OnSeparatorLatencyTextChanged(string value)
            => OnPropertyChanged(nameof(SeparatorQualityHint));

        partial void OnSeparationSharpnessChanged(double value) => PushSeparatorParams();

        // ── Demucs 推論參數(UVR 也是調這兩個)──────────────────────────
        [ObservableProperty] private double _demucsShifts;
        [ObservableProperty] private double _demucsOverlap = 0.25;

        partial void OnDemucsShiftsChanged(double value) => PushDemucsParams();
        partial void OnDemucsOverlapChanged(double value) => PushDemucsParams();

        private void PushDemucsParams()
        {
            if (_suppressPush) return;
            _client.Post("set_demucs_params", new
            {
                shifts = (int)Math.Round(DemucsShifts),
                overlap = DemucsOverlap,
            });
            // 參數變了,已載入的歌要重跑才會反映
            if (DurationSeconds > 0 && IsDemucsSeparation) NeedsReload = true;
        }
        [ObservableProperty] private string _demucsStatus = L.T("尚未偵測");
        [ObservableProperty] private bool _needsReload;

        public bool IsRealtimeSeparation => SeparationEngineIndex == 0;
        public bool IsDemucsSeparation => SeparationEngineIndex == 1;
        public bool IsCustomSeparation => SeparationEngineIndex == 2;

        partial void OnSeparationEngineIndexChanged(int value)
        {
            OnPropertyChanged(nameof(IsRealtimeSeparation));
            OnPropertyChanged(nameof(IsDemucsSeparation));
            OnPropertyChanged(nameof(IsCustomSeparation));
            if (_suppressPush) return;
            var mode = SeparationModes[Math.Clamp(value, 0, SeparationModes.Length - 1)];
            _ = SafeCallAsync("set_separation_engine",
                              value == 1 ? new { mode, model = "htdemucs" } : (object)new { mode });
            NeedsReload = DurationSeconds > 0;
            if (value == 1) _ = ProbeDemucsAsync();
            if (value == 2) _ = RefreshCustomModelsAsync();
        }

        // ── 自訓模型(ONNX)──────────────────────────────────────────────
        public ObservableCollection<string> CustomModels { get; } = [];
        private readonly List<string> _customModelPaths = [];

        [ObservableProperty] private int _customModelIndex = -1;
        [ObservableProperty] private string _customModelStatus = L.T("尚未偵測");

        /// <summary>殘留人聲抑制(0–100%)。越高伴奏裡越聽不到人聲,但和人聲同頻的樂器會變薄。</summary>
        [ObservableProperty] private double _customSuppression;

        /// <summary>
        /// 精修:把第一輪人聲放大再推論一次,並做區段去相關。伴奏殘留更少,代價是推論時間 ×2。
        /// 預設「自動」只在真的跑在 GPU 上時才開 —— CPU 上這個模型本來就不到即時,再 ×2 不實用。
        /// </summary>
        public ObservableCollection<string> CustomRefineModes { get; } = [.. CustomRefineNames()];

        private static string[] CustomRefineNames() =>
            [L.T("自動(有 GPU 才開)"), L.T("開(推論時間 ×2)"), L.T("關")];

        private static readonly string[] RefineKeys = ["auto", "on", "off"];

        [ObservableProperty] private int _customRefineIndex;

        partial void OnCustomRefineIndexChanged(int value)
        {
            if (_suppressPush || value < 0 || value >= RefineKeys.Length) return;
            _client.Post("set_custom_params", new { refine = RefineKeys[value] });
            if (DurationSeconds > 0 && IsCustomSeparation) NeedsReload = true;
        }

        partial void OnCustomModelIndexChanged(int value)
        {
            if (_suppressPush || value < 0 || value >= _customModelPaths.Count) return;
            _ = SafeCallAsync("set_custom_model", new { path = _customModelPaths[value] });
            if (DurationSeconds > 0 && IsCustomSeparation) NeedsReload = true;
        }

        partial void OnCustomSuppressionChanged(double value)
        {
            if (_suppressPush) return;
            _client.Post("set_custom_params", new { suppression = value / 100.0 });
            if (DurationSeconds > 0 && IsCustomSeparation) NeedsReload = true;
        }

        [RelayCommand]
        private async Task RefreshCustomModelsAsync()
        {
            CustomModelStatus = L.T("偵測中…");
            try
            {
                var result = await _client.CallAsync("list_custom_models");
                var selected = result.TryGetProperty("selected", out var sel) ? sel.GetString() ?? "" : "";
                _suppressPush = true;
                try
                {
                    CustomModels.Clear();
                    _customModelPaths.Clear();
                    if (result.TryGetProperty("models", out var models))
                    {
                        foreach (var model in models.EnumerateArray())
                        {
                            var mb = model.GetProperty("bytes").GetDouble() / 1048576.0;
                            CustomModels.Add($"{model.GetProperty("name").GetString()} ({mb:0} MB)");
                            _customModelPaths.Add(model.GetProperty("path").GetString() ?? "");
                        }
                    }
                    // 引擎沒指定時用的是最新的那個,也就是清單的第一個
                    var index = _customModelPaths.IndexOf(selected);
                    CustomModelIndex = CustomModels.Count == 0 ? -1 : Math.Max(0, index);
                    if (result.TryGetProperty("suppression", out var sup))
                        CustomSuppression = Math.Round(sup.GetDouble() * 100);
                    if (result.TryGetProperty("refine", out var refine))
                        CustomRefineIndex = Math.Max(0, Array.IndexOf(RefineKeys, refine.GetString()));
                }
                finally
                {
                    _suppressPush = false;
                }

                var available = result.TryGetProperty("available", out var a) && a.GetBoolean();
                var dir = result.TryGetProperty("dir", out var d) ? d.GetString() : "";
                CustomModelStatus = available
                    ? L.F("可用 · 共 {0} 個模型", CustomModels.Count)
                    : L.F("不可用 —— {0}(模型資料夾:{1})", L.FromEngine(result.TryGetProperty("reason", out var r) ? r.GetString() : ""), dir);
            }
            catch (Exception ex)
            {
                CustomModelStatus = L.F("偵測失敗: {0}", ex.Message);
            }
        }

        partial void OnRemoveVocalsChanged(bool value) => PushSeparationFlags();
        partial void OnRemoveInstrumentalChanged(bool value) => PushSeparationFlags();

        private void PushSeparationFlags()
        {
            if (_suppressPush) return;
            _client.Post("set_separation", new
            {
                remove_vocals = RemoveVocals,
                remove_instrumental = RemoveInstrumental,
            });
        }

        partial void OnSeparationStrengthChanged(double value) => PushSeparatorParams();
        partial void OnSeparationLowCutChanged(double value) => PushSeparatorParams();
        partial void OnSeparationHighCutChanged(double value) => PushSeparatorParams();

        private void PushSeparatorParams()
        {
            if (_suppressPush) return;
            _client.Post("set_separator_params", new
            {
                strength = SeparationStrength / 100.0,
                low_cut = SeparationLowCut,
                high_cut = SeparationHighCut,
                sharpness = SeparationSharpness,
            });
        }

        // ── 裝置 ────────────────────────────────────────────────────────
        public ObservableCollection<AudioDevice> OutputDevices { get; } = [];
        public ObservableCollection<AudioDevice> InputDevices { get; } = [];

        [ObservableProperty] private AudioDevice? _headphoneDevice;
        [ObservableProperty] private AudioDevice? _virtualDevice;
        [ObservableProperty] private AudioDevice? _micDevice;
        [ObservableProperty] private bool _hasVirtualOutput = true;
        [ObservableProperty] private bool _hasVirtualInput = true;
        [ObservableProperty] private string _virtualFamilies = "";

        // ── 首次啟動精靈 ────────────────────────────────────────────────
        private readonly DriverInstaller _driverInstaller = new();
        private readonly UiSettings _uiSettings = UiSettings.Load();

        [ObservableProperty] private bool _showSetupWizard;
        [ObservableProperty] private bool _isInstallingDriver;
        [ObservableProperty] private string _setupMessage = "";
        [ObservableProperty] private bool _setupFailed;

        /// <summary>有沒有附虛擬麥克風元件,決定要不要顯示「安裝」按鈕。</summary>
        [ObservableProperty] private bool _canInstallBundledDriver;

        /// <summary>裝置清單讀到之前不下判斷,免得啟動時介面先鎖一下。</summary>
        private bool _devicesKnown;
        /// <summary>KTISV 自己的虛擬麥克風已經接上(引擎開著時才存在)。</summary>
        private bool _hasOwnMic;
        private bool _hasVbCable;

        /// <summary>Windows 上要有 KTISV 自己的麥克風或 VB-CABLE;其他平台看有沒有虛擬麥克風。</summary>
        public bool VirtualMicReady => OperatingSystem.IsWindows()
            ? _hasOwnMic || _hasVbCable
            : HasVirtualInput && HasVirtualOutput;

        /// <summary>Windows 上沒有虛擬麥克風:除了「使用說明」以外的介面都停用。</summary>
        public bool NeedsVirtualMic => OperatingSystem.IsWindows() && _devicesKnown && !VirtualMicReady;

        public bool IsUiUnlocked => !NeedsVirtualMic;
        public bool ShowRequiredGate => NeedsVirtualMic && SelectedTabIndex != HelpTabIndex;
        public const int HelpTabIndex = 5;

        /// <summary>Discord / OBS 要選的那支麥克風的名稱。</summary>
        public string VirtualMicName => UsesVbCable ? "CABLE Output (VB-Audio Virtual Cable)"
            : OperatingSystem.IsMacOS() ? "BlackHole 2ch" : "KTISV Virtual Mic";

        /// <summary>聲音送進 VB-CABLE,而不是 KTISV 自己的麥克風。</summary>
        public bool UsesVbCable => OperatingSystem.IsWindows() && _hasVbCable
            && (!_hasOwnMic || VirtualDevice?.Name.StartsWith("CABLE", StringComparison.OrdinalIgnoreCase) == true);

        private void RaiseVirtualMicState()
        {
            foreach (var name in new[]
                     {
                         nameof(VirtualMicReady), nameof(NeedsVirtualMic), nameof(IsUiUnlocked),
                         nameof(ShowRequiredGate), nameof(SummaryVirtual), nameof(CanWizardNext),
                         nameof(VirtualMicName), nameof(UsesVbCable),
                     })
                OnPropertyChanged(name);
        }

        public string VirtualStatusText => VirtualMicReady
            ? L.F("已偵測到虛擬音訊裝置:{0}", VirtualFamilies)
            : L.T("沒有偵測到虛擬麥克風");

        // ── 低延遲(耳返品質)────────────────────────────────────────────
        /// <summary>目前分頁。0=YouTube 1=卡拉OK 2=EQ 3=設定</summary>
        [ObservableProperty] private int _selectedTabIndex;

        // ── 介面語言 ────────────────────────────────────────────────────
        public IReadOnlyList<string> Languages { get; } = Localization.Names;

        /// <summary>介面字型:拉丁字母維持預設字型,後面接目前語言的漢字 / 假名 / 諺文字型。</summary>
        public Avalonia.Media.FontFamily UiFont => Localization.Fonts is { } fonts
            ? new($"fonts:Inter#Inter, {fonts}")
            : Avalonia.Media.FontFamily.Default;

        [ObservableProperty] private int _languageIndex;

        public string LanguageHint => L.T("介面語言。切換後立即生效。");

        partial void OnLanguageIndexChanged(int value)
        {
            OnPropertyChanged(nameof(LanguageHint));
            if (_suppressPush) return;
            var code = Localization.CodeAt(value);
            _uiSettings.Language = code;
            _uiSettings.Save();
            Localization.Current = code;
            StatusText = L.T("語言已切換為繁體中文");
        }

        // 960 拿掉了 —— 實機量測中它沒有一次勝出過,只是把延遲往上推。
        // 32 是實測過的下限(獨佔模式 8.8 ms、0 xrun),但預算只剩 0.67 ms,
        // 慢一點的機器會爆音,所以標成「極限」而不是預設。
        public ObservableCollection<string> BlockSizes { get; } = [.. BlockSizeNames()];

        private static string[] BlockSizeNames() =>
        [
            L.T("32 取樣(0.7 ms · 極限)"), L.T("64 取樣(1.3 ms)"), L.T("128 取樣(2.7 ms)"),
            L.T("240 取樣(5 ms)"), L.T("480 取樣(10 ms)"),
        ];

        private static readonly int[] BlockSizeValues = [32, 64, 128, 240, 480];

        private const int DefaultBlockSizeIndex = 2;   // 128

        [ObservableProperty] private bool _isTuning;
        [ObservableProperty] private string _tuneStatus = "";
        [ObservableProperty] private double _tuneProgress;

        /// <summary>
        /// 自動調校延遲。會在實機上逐一測試設定組合,挑出不掉幀的最低延遲。
        ///
        /// 掃描期間會反覆開關音訊串流,所以聲音會斷斷續續 —— 這是預期行為。
        /// </summary>
        [RelayCommand]
        private async Task TuneLatencyAsync()
        {
            if ((MicDevice?.Index ?? -1) < 0 || (HeadphoneDevice?.Index ?? -1) < 0)
            {
                TuneStatus = L.T("需要同時選好麥克風與耳機才能調校");
                return;
            }

            IsTuning = true;
            TuneProgress = 0;
            TuneStatus = L.T("準備中…");
            // 調校要不要試獨佔,直接看上面那個開關 —— 獨佔會鎖住裝置,
            // 那是同一個取捨,沒有必要問兩次。
            var ok = await SafeCallAsync("tune_latency", new
            {
                target_ms = 30.0,
                allow_exclusive = ExclusiveMode,
            });
            if (!ok)
            {
                IsTuning = false;
                TuneStatus = L.T("無法開始調校");
            }
        }

        [ObservableProperty] private bool _exclusiveMode;
        [ObservableProperty] private int _blockSizeIndex = DefaultBlockSizeIndex;
        [ObservableProperty] private string _latencyText = "";
        [ObservableProperty] private string _exclusiveNote = "";

        partial void OnExclusiveModeChanged(bool value) => PushAudioOptions();
        partial void OnBlockSizeIndexChanged(int value) => PushAudioOptions();

        private void PushAudioOptions()
        {
            if (_suppressPush || !IsConnected) return;
            var index = Math.Clamp(BlockSizeIndex, 0, BlockSizeValues.Length - 1);

            // 低延遲設定是「調一次就該一直有效」的東西,存起來,
            // 否則每次重開都退回預設值,使用者得重調一遍。
            _uiSettings.ExclusiveMode = ExclusiveMode;
            _uiSettings.BlockSize = BlockSizeValues[index];
            _uiSettings.Save();

            _ = SafeCallAsync("set_audio_options", new
            {
                exclusive_mode = ExclusiveMode,
                blocksize = BlockSizeValues[index],
            });
        }

        partial void OnHeadphoneDeviceChanged(AudioDevice? value) => PushDevices();
        partial void OnVirtualDeviceChanged(AudioDevice? value)
        {
            OnPropertyChanged(nameof(VirtualMicName));
            OnPropertyChanged(nameof(UsesVbCable));
            PushDevices();
        }
        partial void OnMicDeviceChanged(AudioDevice? value) => PushDevices();

        private void PushDevices()
        {
            if (_suppressPush || !IsConnected) return;
            _client.Post("set_devices", new
            {
                headphone = HeadphoneDevice?.Index ?? -1,
                @virtual = VirtualDevice?.Index ?? -1,
                mic = MicDevice?.Index ?? -1,
            });
        }

        // ── 混音推桿(全部以 dB 為單位)─────────────────────────────────
        [ObservableProperty] private double _musicFaderDb;
        [ObservableProperty] private double _micFaderDb;
        [ObservableProperty] private double _musicToHeadphoneDb;
        [ObservableProperty] private double _musicToVirtualDb = -2;
        [ObservableProperty] private double _micToVirtualDb;
        [ObservableProperty] private double _micMonitorDb = -6;
        [ObservableProperty] private double _masterHeadphoneDb = -2;
        [ObservableProperty] private double _masterVirtualDb = -2;

        [ObservableProperty] private bool _monitorSelf;
        [ObservableProperty] private bool _micMuted;
        [ObservableProperty] private bool _musicMuted;

        partial void OnMusicFaderDbChanged(double value) => PushGain("music_fader", value);
        partial void OnMicFaderDbChanged(double value) => PushGain("mic_fader", value);
        partial void OnMusicToHeadphoneDbChanged(double value) => PushGain("send_music_hp", value);
        partial void OnMusicToVirtualDbChanged(double value) => PushGain("send_music_vc", value);
        partial void OnMicToVirtualDbChanged(double value) => PushGain("send_mic_vc", value);
        partial void OnMicMonitorDbChanged(double value) => PushGain("send_mic_monitor", value);

        /// <summary>
        /// 送給 Discord 那一路的「音樂 vs 歌聲」對時(毫秒,可正可負)。
        /// 只影響「→ 虛擬麥」,自己的耳返不受影響。
        ///
        /// 正值延後音樂(歌聲相對變早)、負值延後歌聲(音樂相對變早)。
        /// 訊號是即時的,沒辦法真的把哪一路提前,所以「提前」一律靠延後
        /// 另一路達成 —— 對使用者來說就是一個可以往兩邊調的數字。
        /// </summary>
        [ObservableProperty] private double _dcDelayMs;

        /// <summary>
        /// 對時沒有功能上的上下限 —— 引擎的延遲線會跟著設定值長大。這個數字
        /// 是記憶體保險絲(60 秒),擋的是少打一個小數點那種手誤,不是擋使用者。
        /// </summary>
        public const double MaxDcDelayMs = 60000;

        /// <summary>推桿預設的半幅。實際會用到的範圍,行程才夠細。</summary>
        private const double DefaultDcSliderSpan = 300;

        private double _dcSliderSpan = DefaultDcSliderSpan;

        /// <summary>
        /// 推桿的兩端。必須跟著打進來的值長大 —— Avalonia 的 Slider 會把
        /// Value 夾在 Minimum/Maximum 之內再寫回綁定,所以推桿若固定在
        /// ±300,使用者在輸入框打的 5000 會被推桿默默改回 300。
        ///
        /// 只長不縮:拖動途中改變行程長度會讓滑塊當場跳位。要縮回細行程
        /// 按「歸零」。
        /// </summary>
        public double DcDelaySliderMax => _dcSliderSpan;
        public double DcDelaySliderMin => -_dcSliderSpan;

        partial void OnDcDelayMsChanged(double value)
        {
            var needed = Math.Max(DefaultDcSliderSpan,
                                  Math.Ceiling(Math.Abs(value) / 100) * 100);
            if (needed > _dcSliderSpan)
            {
                _dcSliderSpan = needed;
                OnPropertyChanged(nameof(DcDelaySliderMax));
                OnPropertyChanged(nameof(DcDelaySliderMin));
            }

            OnPropertyChanged(nameof(DcDelayText));
            OnPropertyChanged(nameof(DcDelayDirectionText));
            if (_suppressPush) return;
            _sender?.SetVcSyncMs(value);
        }

        /// <summary>
        /// 直接打數字的入口 —— 推桿一格好幾毫秒,對不準拍子,而這個值本來
        /// 就常常是抄來的(建議值、上次記下的數字)。負號要吃得下去。
        /// 打不成數字就維持原值,不要把輸入中的半截字當成 0。
        /// </summary>
        public string DcDelayText
        {
            get => DcDelayMs.ToString("0.#", CultureInfo.CurrentCulture);
            set => DcDelayMs = NumericText.ParseOr(value, DcDelayMs,
                                                   -MaxDcDelayMs, MaxDcDelayMs);
        }

        /// <summary>
        /// 把號誌的意思講白話,而且兩邊都要講 —— 只說「音樂延後」的話,
        /// 使用者還要自己推另一邊變成怎樣,而那正是他要判斷的事情。
        /// </summary>
        public string DcDelayDirectionText => DcDelayMs switch
        {
            > 0 => L.F("音樂放慢 {0:0.#} ms   ·   歌聲相對加快", DcDelayMs),
            < 0 => L.F("歌聲放慢 {0:0.#} ms   ·   音樂相對加快", -DcDelayMs),
            _ => L.T("兩邊同步,沒有偏移"),
        };

        [ObservableProperty] private double _dcDelaySuggestedMs;
        [ObservableProperty] private string _dcDelayHint = "";

        /// <summary>從建議起點開始調(= 目前的耳返延遲)。</summary>
        [RelayCommand]
        private void ApplySuggestedDcDelay()
        {
            if (DcDelaySuggestedMs > 0) DcDelayMs = Math.Round(DcDelaySuggestedMs, 1);
        }

        // ── 音遊式校準 ──────────────────────────────────────────────
        [ObservableProperty] private bool _isCalibrating;
        [ObservableProperty] private double _calibrationProgress;
        [ObservableProperty] private string _calibrationStatus = "";
        [ObservableProperty] private string _calibrationResult = "";
        [ObservableProperty] private double _calibrationOffsetMs;
        [ObservableProperty] private bool _hasCalibrationResult;

        /// <summary>
        /// 放四拍「1 2 3 4」讓你跟著念,量你的聲音實際落在哪裡。
        ///
        /// 比用耳朵調準的地方在於它量的是實際數字:你聽到拍子、開口、聲音被
        /// 收進混音,整個迴圈花了多久 —— 那正是要補的對時量。
        /// </summary>
        [RelayCommand]
        private async Task StartCalibrationAsync()
        {
            if (!IsAudioRunning)
            {
                CalibrationStatus = L.T("請先按「啟動音訊」");
                return;
            }

            IsCalibrating = true;
            HasCalibrationResult = false;
            CalibrationResult = "";
            CalibrationProgress = 0;
            CalibrationStatus = L.T("準備…");

            if (!await SafeCallAsync("start_calibration"))
            {
                IsCalibrating = false;
                CalibrationStatus = L.T("無法開始校準 —— 麥克風與耳機都要選好");
            }
        }

        [RelayCommand]
        private void CancelCalibration()
        {
            _client.Post("cancel_calibration", new { });
            IsCalibrating = false;
            CalibrationStatus = L.T("已取消");
        }

        private void OnCalibrationDone(JsonElement data)
        {
            IsCalibrating = false;
            CalibrationProgress = 100;

            if (!data.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            {
                HasCalibrationResult = false;
                CalibrationStatus = data.TryGetProperty("reason", out var why)
                    ? L.FromEngine(why.GetString() ?? "校準失敗") : L.T("校準失敗");
                return;
            }

            var offset = data.TryGetProperty("offset_ms", out var o) ? o.GetDouble() : 0;
            var spread = data.TryGetProperty("spread_ms", out var sp) ? sp.GetDouble() : 0;
            var beats = data.TryGetProperty("beats_detected", out var bd) ? bd.GetInt32() : 0;
            var used = data.TryGetProperty("beats_used", out var bu) ? bu.GetInt32() : 0;
            var reliable = data.TryGetProperty("reliable", out var rl) && rl.GetBoolean();
            var warning = L.FromEngine(
                data.TryGetProperty("warning", out var wn) ? wn.GetString() : "");

            CalibrationOffsetMs = Math.Round(offset, 1);
            HasCalibrationResult = true;

            var direction = offset > 0 ? L.T("你的聲音比拍子晚") : L.T("你的聲音比拍子早");
            CalibrationStatus = L.F("量到 {0:+0.#;-0.#;0} ms —— {1}", offset, direction);
            CalibrationResult =
                L.F("抓到 {0}/{1} 拍,每拍差距 {2:0.#} ms", beats, used, spread)
                + (reliable ? "" : L.T("  ·  這次量得不穩,建議再測一次"))
                + (string.IsNullOrEmpty(warning) ? "" : "  ·  " + warning);
        }

        /// <summary>把量到的偏移套進對時。</summary>
        [RelayCommand]
        private void ApplyCalibration()
        {
            if (!HasCalibrationResult) return;
            DcDelayMs = CalibrationOffsetMs;
            CalibrationStatus = L.F("已套用 {0:+0.#;-0.#;0} ms", CalibrationOffsetMs);
        }

        /// <summary>
        /// 對時歸零,回到「完全不動」的基準點。順便把推桿行程收回預設 ——
        /// 之前打過大數字的話行程會被撐長,細部就變得難調。這裡是唯一會
        /// 收縮的時機:值已經是 0,不可能正在拖動。
        /// </summary>
        [RelayCommand]
        private void ResetDcDelay()
        {
            DcDelayMs = 0;
            if (_dcSliderSpan == DefaultDcSliderSpan) return;
            _dcSliderSpan = DefaultDcSliderSpan;
            OnPropertyChanged(nameof(DcDelaySliderMax));
            OnPropertyChanged(nameof(DcDelaySliderMin));
        }

        /// <summary>
        /// 耳機改聽「送給 Discord 的那一份」。
        ///
        /// 平常耳機聽的是還沒對時的本地混音,所以對時怎麼調都感覺不到,
        /// 只能靠對方回報。打開這個之後同一份訊號分兩端 —— 一端進耳機、
        /// 一端進虛擬麥 —— 就能自己聽著調。
        /// </summary>
        [ObservableProperty] private bool _monitorSend;

        partial void OnMonitorSendChanged(bool value) => PushFlag("monitor_send", value);

        // ── 升 key / 降 key ─────────────────────────────────────────────
        //
        // 只動音樂,不動你的聲音 —— 目的正是讓歌配合你的音域,而不是反過來。
        // 引擎在 0 半音時整條旁通,所以「原調」是真的沒有任何處理。
        public const int MaxPitchSemitones = 12;

        [ObservableProperty] private double _musicPitchSemitones;
        [ObservableProperty] private string _musicPitchLatencyHint = "";

        /// <summary>「原調」/「+2」/「−3」。用真正的減號,對齊時比較好看。</summary>
        public string MusicPitchText => MusicPitchSemitones == 0
            ? L.T("原調")
            : $"{(MusicPitchSemitones > 0 ? "+" : "−")}{Math.Abs(MusicPitchSemitones):0}";

        /// <summary>把半音換算成音樂人習慣的說法。</summary>
        public string MusicPitchDetail
        {
            get
            {
                var steps = (int)Math.Round(MusicPitchSemitones);
                if (steps == 0) return L.T("沒有做任何變調處理");
                var direction = steps > 0 ? L.T("升") : L.T("降");
                var count = Math.Abs(steps);
                return count % 12 == 0
                    ? L.F("{0} {1} 個半音(整整一個八度)", direction, count)
                    : L.F("{0} {1} 個半音", direction, count);
            }
        }

        partial void OnMusicPitchSemitonesChanged(double value)
        {
            OnPropertyChanged(nameof(MusicPitchText));
            OnPropertyChanged(nameof(MusicPitchDetail));
            if (_suppressPush) return;
            _client.Post("set_music_pitch", new { semitones = Math.Round(value) });
        }

        [RelayCommand]
        private void PitchUp() => ShiftPitch(1);

        [RelayCommand]
        private void PitchDown() => ShiftPitch(-1);

        [RelayCommand]
        private void ResetPitch() => MusicPitchSemitones = 0;

        private void ShiftPitch(int steps) => MusicPitchSemitones = Math.Clamp(
            Math.Round(MusicPitchSemitones) + steps,
            -MaxPitchSemitones, MaxPitchSemitones);

        // ── 麥克風回音 ──────────────────────────────────────────────────
        //
        // 卡拉 OK 機那顆 ECHO 旋鈕。預設關閉 —— 開著唱歌好聽,講話會變得
        // 很難聽懂。四個參數都以百分比呈現,和其他效果的推桿一致。
        [ObservableProperty] private bool _micEchoEnabled;
        [ObservableProperty] private double _micEchoDelayMs = 180;
        [ObservableProperty] private double _micEchoFeedback = 35;
        [ObservableProperty] private double _micEchoMix = 25;
        [ObservableProperty] private double _micEchoDamping = 35;

        partial void OnMicEchoEnabledChanged(bool value) => PushMicEcho();
        partial void OnMicEchoDelayMsChanged(double value) => PushMicEcho();
        partial void OnMicEchoFeedbackChanged(double value) => PushMicEcho();
        partial void OnMicEchoMixChanged(double value) => PushMicEcho();
        partial void OnMicEchoDampingChanged(double value) => PushMicEcho();

        // ── 麥克風降噪(電流聲)────────────────────────────────────
        //
        // 「電流聲」通常是兩種東西:50/60 Hz 的電源哼聲(窄頻,陷波切得掉)
        // 與前級的寬頻嘶聲(跟人聲重疊,只能在沒出聲時壓下去)。兩個開關
        // 分開,因為使用者的環境往往只有其中一種。
        [ObservableProperty] private bool _micDenoiseEnabled;
        [ObservableProperty] private bool _micGateEnabled = true;
        [ObservableProperty] private int _micHumIndex;          // 0=關 1=50Hz 2=60Hz
        [ObservableProperty] private double _micGateMarginDb = 12;
        [ObservableProperty] private double _micGateReductionDb = 18;
        [ObservableProperty] private string _micNoiseFloorText = "";

        public ObservableCollection<string> HumOptions { get; } = [.. HumOptionNames()];

        private static string[] HumOptionNames() =>
            [L.T("不切哼聲"), L.T("50 Hz(台灣以外多數地區)"), L.T("60 Hz(台灣 / 日本西部 / 美洲)")];

        private static readonly double[] HumFrequencies = [0, 50, 60];

        partial void OnMicDenoiseEnabledChanged(bool value) => PushMicDenoise();
        partial void OnMicGateEnabledChanged(bool value) => PushMicDenoise();
        partial void OnMicHumIndexChanged(int value) => PushMicDenoise();
        partial void OnMicGateMarginDbChanged(double value) => PushMicDenoise();
        partial void OnMicGateReductionDbChanged(double value) => PushMicDenoise();

        private void PushMicDenoise(bool learn = false)
        {
            if (_suppressPush) return;
            var hum = HumFrequencies[Math.Clamp(MicHumIndex, 0, HumFrequencies.Length - 1)];
            _client.Post("set_mic_denoise", new
            {
                enabled = MicDenoiseEnabled,
                gate_enabled = MicGateEnabled,
                hum_hz = hum,
                margin_db = MicGateMarginDb,
                reduction_db = MicGateReductionDb,
                learn,
                learn_seconds = 1.5,
            });
        }

        /// <summary>
        /// 重新學底噪:接下來一秒半收到的音量當作底噪,門檻跟著重設。
        /// 換麥克風或換環境之後按一次就好 —— 平常它自己會慢慢跟上。
        /// </summary>
        [RelayCommand]
        private void LearnNoiseFloor()
        {
            PushMicDenoise(learn: true);
            MicNoiseFloorText = L.T("正在聽底噪…請保持安靜一秒半");
        }

        private void PushMicEcho()
        {
            if (_suppressPush) return;
            _client.Post("set_mic_echo", new
            {
                enabled = MicEchoEnabled,
                delay_ms = MicEchoDelayMs,
                feedback = MicEchoFeedback / 100.0,
                mix = MicEchoMix / 100.0,
                damping = MicEchoDamping / 100.0,
            });
        }
        partial void OnMasterHeadphoneDbChanged(double value) => PushGain("master_hp", value);
        partial void OnMasterVirtualDbChanged(double value) => PushGain("master_vc", value);

        partial void OnMonitorSelfChanged(bool value) => PushFlag("monitor_self", value);
        partial void OnMicMutedChanged(bool value) => PushFlag("mic_muted", value);
        partial void OnMusicMutedChanged(bool value) => PushFlag("music_muted", value);

        private void PushGain(string name, double db)
        {
            if (_suppressPush) return;
            _sender?.SetGainDb(name, db);
        }

        private void PushFlag(string name, bool value)
        {
            if (_suppressPush) return;
            _client.Post("set_flag", new { name, value });
        }

        // ── EQ 對引擎的出口(IEqBridge)─────────────────────────────────
        void IEqBridge.PushGains(string target, double[] gains)
            => _sender?.SetEqGains(target, gains);

        void IEqBridge.PushEnabled(string target, bool enabled)
            => _client.Post("eq_enable", new { target, enabled });

        void IEqBridge.PushBandShape(string target, int index, double frequency, double q)
            => _client.Post("eq_set_band", new { target, index, freq = frequency, q });

        async Task<EqBandSpec[]?> IEqBridge.AddBandAsync(string target, double frequency)
            => await CallEqStructureAsync("eq_add_band", new { target, freq = frequency });

        async Task<EqBandSpec[]?> IEqBridge.RemoveBandAsync(string target, int index)
            => await CallEqStructureAsync("eq_remove_band", new { target, index });

        void IEqBridge.PushAutoHeadroom(string target, bool enabled)
            => _client.Post("eq_set_headroom", new { target, enabled });

        async Task<EqResponse?> IEqBridge.GetResponseAsync(string target)
        {
            if (!IsConnected) return null;
            // 先把還在排隊的推桿值送出去,曲線才會是最新的增益算出來的
            _sender?.Flush();
            var result = await _client.CallAsync("eq_response", new { target, points = 160 });
            if (!result.TryGetProperty("db", out var db) || db.ValueKind != JsonValueKind.Array)
                return null;
            var headroom = result.TryGetProperty("headroom_db", out var h) ? h.GetDouble() : 0;
            return new EqResponse([.. db.EnumerateArray().Select(v => v.GetDouble())], headroom);
        }

        /// <summary>
        /// 增刪頻段。先把待送的推桿值倒乾淨 —— eq_set_all 是照索引對應的,
        /// 讓它排在增刪之後才送達的話,整排增益會位移一格。
        /// </summary>
        private async Task<EqBandSpec[]?> CallEqStructureAsync(string command, object args)
        {
            _sender?.Flush();
            try
            {
                return ReadBands(await _client.CallAsync(command, args));
            }
            catch (Exception ex)
            {
                AppendLog($"{command}: {ex.Message}");
                StatusText = ex.Message;
                return null;
            }
        }

        /// <summary>把引擎回傳的 bands 陣列讀成頻段設定。</summary>
        private static EqBandSpec[]? ReadBands(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object
                || !element.TryGetProperty("bands", out var bands)
                || bands.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            return [.. bands.EnumerateArray().Select(band => new EqBandSpec(
                band.TryGetProperty("freq", out var f) ? f.GetDouble() : 1000,
                band.TryGetProperty("gain", out var g) ? g.GetDouble() : 0,
                band.TryGetProperty("q", out var q) ? q.GetDouble() : 1.41))];
        }

        /// <summary>
        /// 向引擎拿目前真正的頻段配置。頻段可增可刪,前端寫死的預設值只是
        /// 連線前的擺設,連上之後一定要以引擎為準。
        /// </summary>
        private async Task LoadEqLayoutAsync()
        {
            try
            {
                var info = await _client.CallAsync("eq_info");
                if (info.TryGetProperty("music", out var music)
                    && ReadBands(music) is { } musicBands)
                {
                    MusicEq.LoadBands(musicBands);
                }
                if (info.TryGetProperty("mic", out var mic)
                    && ReadBands(mic) is { } micBands)
                {
                    MicEq.LoadBands(micBands);
                }
            }
            catch (Exception ex)
            {
                AppendLog($"eq_info: {ex.Message}");
            }
        }

        // ── 啟動 ────────────────────────────────────────────────────────
        public async Task InitializeAsync()
        {
            try
            {
                StatusText = L.T("正在啟動音訊引擎…");
                _client = await _host.StartAsync();

                _client.EventReceived += OnEngineEvent;
                _client.Disconnected += OnDisconnected;
                _client.DispatchError += ex => Dispatcher.UIThread.Post(
                    () => AppendLog(L.F("訊息處理錯誤(連線仍正常):{0}", ex.Message)));
                _sender = new ParameterSender(_client);

                IsConnected = true;
                // 引擎重新啟動後預設會推電平表;視窗正縮小的話要再說一次
                if (!IsWindowShown) _client.Post("set_meters", new { enabled = false });
                EngineVersion = _host.EngineVersion;
                EngineProblem = "";

                await RefreshDevicesAsync();
                // 排在裝置清單之後:存檔裡的裝置要能覆蓋掉清單挑出的預設值
                await RestoreSavedSettingsAsync();
                await LoadStatusAsync();
                await LoadEqLayoutAsync();
                await ShowLibraryAsync();
                // 「分離模型」頁在引擎連上之前就載入了,那次讀不到清單,這裡補讀
                await RefreshModelChoicesCommand.ExecuteAsync(null);
                PushYouTubeOptions();
                RestoreLowLatencySettings();
                PushAllGains();

                StatusText = L.T("引擎已就緒 —— 選好裝置後按「啟動音訊」");
                AppendLog(L.F("引擎 {0} 已連線({1})", EngineVersion, _host.Description));

                if (!HasFfmpeg)
                    AppendLog(L.T("警告:找不到 ffmpeg,無法解碼音源。請執行 pip install imageio-ffmpeg"));

                // 沒有虛擬麥克風時彈出首次啟動精靈(除非使用者說過略過)
                EvaluateSetupState();
            }
            catch (Exception ex)
            {
                IsConnected = false;
                StatusText = L.T("引擎啟動失敗");
                AppendLog(ex.Message);
                // _sender 還沒建立 = 根本沒連上,同一個行程內可以直接重試;
                // 連上之後才失敗的話,重試會多開一個引擎,請使用者重開程式。
                CanRetryEngine = _sender is null;
                EngineProblemDetail = ex.Message;
                EngineProblem = CanRetryEngine
                    ? Platform.Capabilities.IsMobile
                        ? L.T("音訊引擎沒有啟動,所以現在還不能播放。請按「重試」;仍然不行就把 KTISV 完全關閉再開啟,或重新安裝。")
                        : L.T("音訊引擎沒有啟動,所以現在還不能播放。請依序試:按「重試」;確認防毒軟體沒有隔離 engine-bin\\ktisv-engine;仍然不行就重新安裝 KTISV。")
                    : L.T("音訊引擎啟動時發生錯誤。請關閉 KTISV 再重新開啟;仍然不行就重新安裝。");
            }
        }

        /// <summary>
        /// 把上次調好的低延遲設定放回去。ApplyStatus() 剛把引擎的預設值
        /// 灌進 UI,所以這一步要排在它後面,否則會被蓋掉。
        /// </summary>
        private void RestoreLowLatencySettings()
        {
            var saved = Array.IndexOf(BlockSizeValues, _uiSettings.BlockSize);

            _suppressPush = true;
            try
            {
                ExclusiveMode = _uiSettings.ExclusiveMode;
                BlockSizeIndex = saved >= 0 ? saved : DefaultBlockSizeIndex;
            }
            finally
            {
                _suppressPush = false;
            }

            PushAudioOptions();
        }

        /// <summary>把 UI 上的預設值推給引擎,讓兩邊一開始就一致。</summary>
        private void PushAllGains()
        {
            _client.Post("set_gains", new
            {
                db = new Dictionary<string, double>
                {
                    ["music_fader"] = MusicFaderDb,
                    ["mic_fader"] = MicFaderDb,
                    ["send_music_hp"] = MusicToHeadphoneDb,
                    ["send_music_vc"] = MusicToVirtualDb,
                    ["send_mic_vc"] = MicToVirtualDb,
                    ["send_mic_monitor"] = MicMonitorDb,
                    ["master_hp"] = MasterHeadphoneDb,
                    ["master_vc"] = MasterVirtualDb,
                },
            });
        }

        /// <summary>
        /// 整份狀態套回介面,**包含設定值**。只在啟動、還原存檔、自動調校之後呼叫。
        /// </summary>
        private async Task LoadStatusAsync()
        {
            var status = await _client.CallAsync("get_status");
            ApplySettings(status);
            ApplyStatus(status);
        }

        /// <summary>
        /// 套用「引擎自己會變」的即時狀態。引擎每秒推送一次,走的就是這裡。
        ///
        /// 這裡**不能**寫任何使用者可以調的值。設定只有這個前端會改,引擎推回來的
        /// 最多是它剛剛收到的舊值 —— 使用者正在拖的推桿會被一秒拉回一次。
        /// 設定值要放進 <see cref="ApplySettings"/>。
        /// </summary>
        private void ApplyStatus(JsonElement status)
        {
            if (status.ValueKind != JsonValueKind.Object) return;
            _suppressPush = true;
            try
            {
                if (status.TryGetProperty("running", out var running))
                    IsAudioRunning = running.GetBoolean();
                if (status.TryGetProperty("ffmpeg", out var ffmpeg))
                    HasFfmpeg = ffmpeg.GetBoolean();

                if (status.TryGetProperty("player", out var player)) ApplyPlayerState(player);

                if (status.TryGetProperty("xruns", out var xruns)
                    && status.TryGetProperty("cpu", out var cpu))
                {
                    DiagnosticsText = $"CPU {cpu.GetDouble() * 100:0.#}%   ·   xrun {xruns.GetInt32()}";
                }

                if (status.TryGetProperty("music_pitch", out var pitch)
                    && pitch.ValueKind == JsonValueKind.Object)
                {
                    // 變調是唯一會讓音樂路徑多出延遲的東西,而它剛好也是使用者
                    // 自己開的 —— 講清楚代價,不要讓他以為是機器變慢了。
                    var latency = pitch.TryGetProperty("latency_ms", out var ms)
                        ? ms.GetDouble() : 0;
                    MusicPitchLatencyHint = latency > 0
                        ? L.F("變調讓音樂多 {0:0.#} ms 延遲(你的歌聲與對方聽到的相對時間不受影響)", latency)
                        : "";
                }

                if (status.TryGetProperty("separator", out var sep)
                    && sep.TryGetProperty("latency_ms", out var lat)
                    && lat.ValueKind == JsonValueKind.Number)
                {
                    var latency = lat.GetDouble();
                    SeparatorLatencyText = latency > 0 ? L.F("延遲約 {0:0.#} ms。", latency) : "";
                }

                if (status.TryGetProperty("mic_denoise", out var dn)
                    && dn.ValueKind == JsonValueKind.Object
                    && dn.TryGetProperty("floor_db", out var df)
                    && dn.TryGetProperty("threshold_db", out var dt))
                {
                    MicNoiseFloorText = MicDenoiseEnabled
                        ? L.F("底噪 {0:0.#} dB · 閘門門檻 {1:0.#} dB", df.GetDouble(), dt.GetDouble())
                        : "";
                }

                DcDelaySuggestedMs =
                    status.TryGetProperty("vc_sync_suggested_ms", out var sug)
                    && sug.ValueKind == JsonValueKind.Number ? sug.GetDouble() : 0;
                DcDelayHint = DcDelaySuggestedMs > 0
                    ? L.F("建議從 {0:0.#} ms 起(= 目前耳返延遲),再往兩邊微調", DcDelaySuggestedMs)
                    : L.T("建議值需要同時選好麥克風與耳機");

                ApplyLatency(status);
            }
            finally
            {
                _suppressPush = false;
            }
        }

        /// <summary>把引擎目前的設定值寫回介面上的控制項(不會再回送給引擎)。</summary>
        private void ApplySettings(JsonElement status)
        {
            if (status.ValueKind != JsonValueKind.Object) return;
            var previousEngine = SeparationEngineIndex;
            _suppressPush = true;
            try
            {
                ApplyDeviceSelection(status);
                ApplyMixerSettings(status);

                if (status.TryGetProperty("music_eq", out var musicEq))
                    MusicEq.LoadFrom(ReadGains(musicEq), ReadEnabled(musicEq), ReadAutoHeadroom(musicEq));
                if (status.TryGetProperty("mic_eq", out var micEq))
                    MicEq.LoadFrom(ReadGains(micEq), ReadEnabled(micEq), ReadAutoHeadroom(micEq));

                ApplySeparationSettings(status);

                if (TryGetNumber(status, "vc_sync_ms", out var delay))
                    DcDelayMs = delay;

                if (status.TryGetProperty("music_pitch", out var pitch)
                    && pitch.ValueKind == JsonValueKind.Object
                    && TryGetNumber(pitch, "semitones", out var semitones))
                {
                    MusicPitchSemitones = semitones;
                }

                if (status.TryGetProperty("mic_echo", out var echo)
                    && echo.ValueKind == JsonValueKind.Object)
                {
                    if (echo.TryGetProperty("enabled", out var on)) MicEchoEnabled = on.GetBoolean();
                    if (TryGetNumber(echo, "delay_ms", out var ms)) MicEchoDelayMs = ms;
                    if (TryGetNumber(echo, "feedback", out var fb)) MicEchoFeedback = fb * 100;
                    if (TryGetNumber(echo, "mix", out var mix)) MicEchoMix = mix * 100;
                    if (TryGetNumber(echo, "damping", out var damping)) MicEchoDamping = damping * 100;
                }

                if (status.TryGetProperty("mic_denoise", out var dn)
                    && dn.ValueKind == JsonValueKind.Object)
                {
                    if (dn.TryGetProperty("enabled", out var de)) MicDenoiseEnabled = de.GetBoolean();
                    if (dn.TryGetProperty("gate_enabled", out var dg)) MicGateEnabled = dg.GetBoolean();
                    if (TryGetNumber(dn, "hum_hz", out var hum))
                    {
                        var idx = Array.IndexOf(HumFrequencies, hum);
                        if (idx >= 0) MicHumIndex = idx;
                    }
                    if (TryGetNumber(dn, "margin_db", out var margin)) MicGateMarginDb = margin;
                    if (TryGetNumber(dn, "reduction_db", out var reduction))
                        MicGateReductionDb = reduction;
                }

                if (status.TryGetProperty("exclusive_mode", out var exclusive))
                    ExclusiveMode = exclusive.GetBoolean();
                if (status.TryGetProperty("blocksize", out var blocksize))
                {
                    var index = Array.IndexOf(BlockSizeValues, blocksize.GetInt32());
                    if (index >= 0) BlockSizeIndex = index;
                }
            }
            finally
            {
                _suppressPush = false;
            }

            // 回填時推送被抑制,切到離線引擎該做的偵測要自己補上
            if (SeparationEngineIndex != previousEngine)
            {
                if (IsDemucsSeparation) _ = ProbeDemucsAsync();
                if (IsCustomSeparation) _ = RefreshCustomModelsAsync();
            }
        }

        private void ApplyDeviceSelection(JsonElement status)
        {
            AudioDevice? Find(string name, IEnumerable<AudioDevice> devices)
            {
                if (!status.TryGetProperty(name, out var value)) return null;
                if (value.ValueKind != JsonValueKind.Number) return AudioDevice.None;
                return Pick(devices, value.GetInt32());
            }

            if (Find("headphone_device", OutputDevices) is { } headphone) HeadphoneDevice = headphone;
            if (Find("virtual_device", OutputDevices) is { } virtualOut) VirtualDevice = virtualOut;
            if (Find("mic_device", InputDevices) is { } mic) MicDevice = mic;
        }

        private void ApplyMixerSettings(JsonElement status)
        {
            if (!status.TryGetProperty("params", out var mixer)
                || mixer.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            void Gain(string name, Action<double> apply)
            {
                if (TryGetNumber(mixer, name, out var linear)) apply(LinearToDb(linear));
            }

            void Flag(string name, Action<bool> apply)
            {
                if (mixer.TryGetProperty(name, out var value)
                    && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    apply(value.GetBoolean());
                }
            }

            Gain("music_fader", v => MusicFaderDb = v);
            Gain("mic_fader", v => MicFaderDb = v);
            Gain("send_music_hp", v => MusicToHeadphoneDb = v);
            Gain("send_music_vc", v => MusicToVirtualDb = v);
            Gain("send_mic_vc", v => MicToVirtualDb = v);
            Gain("send_mic_monitor", v => MicMonitorDb = v);
            Gain("master_hp", v => MasterHeadphoneDb = v);
            Gain("master_vc", v => MasterVirtualDb = v);

            Flag("monitor_self", v => MonitorSelf = v);
            Flag("monitor_send", v => MonitorSend = v);
            Flag("mic_muted", v => MicMuted = v);
            Flag("music_muted", v => MusicMuted = v);
        }

        private void ApplySeparationSettings(JsonElement status)
        {
            if (status.TryGetProperty("separator", out var sep))
            {
                if (sep.TryGetProperty("quality", out var quality))
                {
                    var index = Array.IndexOf(QualityKeys, quality.GetString());
                    if (index >= 0) SeparatorQualityIndex = index;
                }
                if (TryGetNumber(sep, "strength", out var strength)) SeparationStrength = strength * 100;
                if (TryGetNumber(sep, "low_cut", out var low)) SeparationLowCut = low;
                if (TryGetNumber(sep, "high_cut", out var high)) SeparationHighCut = high;
            }
            if (TryGetNumber(status, "separator_sharpness", out var sharpness))
                SeparationSharpness = sharpness;

            if (TryGetNumber(status, "demucs_shifts", out var shifts)) DemucsShifts = shifts;
            if (TryGetNumber(status, "demucs_overlap", out var overlap)) DemucsOverlap = overlap;
            if (TryGetNumber(status, "custom_suppression", out var suppression))
                CustomSuppression = Math.Round(suppression * 100);
            if (status.TryGetProperty("custom_refine", out var refineMode))
                CustomRefineIndex = Math.Max(0, Array.IndexOf(RefineKeys, refineMode.GetString()));

            if (status.TryGetProperty("separation_engine", out var engine))
            {
                var index = Array.IndexOf(SeparationModes, engine.GetString());
                if (index >= 0) SeparationEngineIndex = index;
            }

            if (status.TryGetProperty("remove_vocals", out var rv)) RemoveVocals = rv.GetBoolean();
            if (status.TryGetProperty("remove_instrumental", out var ri))
                RemoveInstrumental = ri.GetBoolean();
        }

        private static bool TryGetNumber(JsonElement element, string name, out double value)
        {
            value = 0;
            if (!element.TryGetProperty(name, out var property)
                || property.ValueKind != JsonValueKind.Number)
            {
                return false;
            }
            value = property.GetDouble();
            return true;
        }

        /// <summary>引擎存的是線性增益,推桿用 dB。-60 dB 以下引擎視為靜音。</summary>
        private static double LinearToDb(double linear) =>
            linear <= 0.001 ? -60 : Math.Round(20 * Math.Log10(linear), 2);

        /// <summary>
        /// 套回上次按「儲存設定」存下的內容。引擎負責套用,之後的
        /// <see cref="LoadStatusAsync"/> 再把結果顯示到介面上。
        /// </summary>
        private async Task RestoreSavedSettingsAsync()
        {
            try
            {
                var result = await _client.CallAsync("restore_settings");
                if (result.TryGetProperty("errors", out var errors)
                    && errors.ValueKind == JsonValueKind.Array)
                {
                    foreach (var error in errors.EnumerateArray())
                        AppendLog(L.F("有部分設定沒能還原:{0}", error.GetString()));
                }
                if (result.TryGetProperty("restored", out var restored) && restored.GetBoolean())
                    AppendLog(L.T("已載回上次儲存的設定"));
            }
            catch (Exception ex)
            {
                // 還原只是便利功能,失敗時用預設值照常啟動
                AppendLog($"restore_settings: {ex.Message}");
            }
        }

        private void ApplyLatency(JsonElement status)
        {
            if (!status.TryGetProperty("latency", out var latency)
                || latency.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (!IsAudioRunning)
            {
                LatencyText = "";
            }
            else if (latency.TryGetProperty("monitor_ms", out var monitor)
                     && monitor.ValueKind == JsonValueKind.Number)
            {
                var ms = monitor.GetDouble();
                LatencyText = L.F("耳返延遲 {0:0.#} ms —— {1}", ms, LatencyVerdict(ms));
            }
            else
            {
                LatencyText = L.T("耳返延遲:需要同時選好麥克風與耳機");
            }

            var active = status.TryGetProperty("exclusive_active", out var a)
                         && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(x => x.GetString()).ToArray()
                : [];
            var notes = status.TryGetProperty("exclusive_notes", out var n)
                        && n.ValueKind == JsonValueKind.Array
                ? n.EnumerateArray().Select(x => x.GetString()).ToArray()
                : [];

            var formatNotes = status.TryGetProperty("format_notes", out var f)
                              && f.ValueKind == JsonValueKind.Array
                ? f.EnumerateArray().Select(x => x.GetString()).ToArray()
                : [];

            var lines = new List<string?>();
            if (ExclusiveMode)
            {
                if (notes.Length > 0)
                    lines.AddRange(notes.Select(L.FromEngine));
                else if (active.Length > 0)
                    lines.Add(L.F("獨佔生效:{0}", L.List(active.Select(L.FromEngine))));
            }
            // 取樣率轉換跟獨佔模式無關,開不開都要講 —— 這是「聽起來怪」
            // 的時候第一個要看的線索。
            lines.AddRange(formatNotes.Select(L.FromEngine));
            ExclusiveNote = string.Join("\n", lines);

            ApplyHostApiWarning(status);
        }

        /// <summary>
        /// 麥克風或耳機掛在高延遲的 host API 上時講清楚。
        ///
        /// 同一支耳麥在 MME 下 PortAudio 回報 90 ms、DirectSound 120 ms,
        /// WASAPI 只有 3 ms —— 這個差距比底下所有緩衝調整加起來還大,
        /// 而裝置名稱在清單裡長得幾乎一樣,不講使用者不會知道自己選錯了。
        /// </summary>
        private void ApplyHostApiWarning(JsonElement status)
        {
            if (!status.TryGetProperty("slow_roles", out var slow)
                || slow.ValueKind != JsonValueKind.Array)
            {
                HostApiWarning = "";
                return;
            }

            var names = status.TryGetProperty("hostapis", out var h)
                        && h.ValueKind == JsonValueKind.Object ? h : default;

            var parts = new List<string>();
            foreach (var role in slow.EnumerateArray())
            {
                var key = role.GetString() ?? "";
                var label = key == "mic" ? L.T("麥克風") : L.T("耳機");
                var api = names.ValueKind == JsonValueKind.Object
                          && names.TryGetProperty(key, out var v)
                    ? v.GetString() ?? "?" : "?";
                parts.Add(L.F("{0}走 {1}", label, api));
            }

            HostApiWarning = parts.Count == 0
                ? ""
                : L.F("{0} —— 這是高延遲路徑。請在裝置清單裡改選同名的 WASAPI 版本,那一項就能省下數十毫秒。", L.List(parts));
        }

        [ObservableProperty] private string _hostApiWarning = "";

        private static string LatencyVerdict(double ms) => ms switch
        {
            < 10 => L.T("察覺不到"),
            < 20 => L.T("唱歌沒問題"),
            < 30 => L.T("明顯,講話會有點怪"),
            _ => L.T("會干擾發聲,建議開啟獨佔模式"),
        };

        private static double[] ReadGains(JsonElement element) =>
            element.TryGetProperty("gains", out var g) && g.ValueKind == JsonValueKind.Array
                ? g.EnumerateArray().Select(x => x.GetDouble()).ToArray()
                : [];

        private static bool? ReadAutoHeadroom(JsonElement element) =>
            element.TryGetProperty("auto_headroom", out var value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? value.GetBoolean()
                : null;

        private static bool ReadEnabled(JsonElement element) =>
            !element.TryGetProperty("enabled", out var e) || e.GetBoolean();

        private void ApplyPlayerState(JsonElement player)
        {
            var wasSuppressed = _suppressPush;
            _suppressPush = true;
            try
            {
                if (player.TryGetProperty("playing", out var playing)) IsPlaying = playing.GetBoolean();
                if (player.TryGetProperty("duration", out var duration)) DurationSeconds = duration.GetDouble();
                if (!_userIsSeeking && player.TryGetProperty("position", out var position))
                {
                    PositionSeconds = position.GetDouble();
                    Lyrics.UpdatePosition(PositionSeconds);
                }
                if (player.TryGetProperty("loop", out var loop)) Loop = loop.GetBoolean();
            }
            finally
            {
                _suppressPush = wasSuppressed;
            }
        }

        // ── 引擎事件 ────────────────────────────────────────────────────
        private void OnEngineEvent(string name, JsonElement data)
        {
            Dispatcher.UIThread.Post(() =>
            {
                // 這裡已經離開通道的 try/catch(DispatchError):一筆格式不對的事件
                // 若直接拋在 UI 執行緒上,整個程式就結束了。
                try
                {
                    HandleEngineEvent(name, data);
                }
                catch (Exception ex)
                {
                    AppendLog(L.F("訊息處理錯誤(連線仍正常):{0}", ex.Message));
                }
            });
        }

        private void HandleEngineEvent(string name, JsonElement data)
        {
            switch (name)
            {
                case "meters":
                    UpdateMeters(data);
                    break;

                case "player":
                    ApplyPlayerState(data);
                    break;

                case "status":
                    ApplyStatus(data);
                    break;

                case "progress":
                    if (data.TryGetProperty("stage", out var stage))
                        ProgressStage = L.FromEngine(stage.GetString());
                    if (data.TryGetProperty("value", out var value))
                        Progress = value.GetDouble() * 100;
                    if (data.TryGetProperty("busy", out var busy))
                        IsBusy = busy.GetBoolean();
                    break;

                case "loaded":
                    OnMediaLoaded(data);
                    break;

                case "load_failed":
                    IsBusy = false;
                    var error = data.TryGetProperty("error", out var e) ? e.GetString() : L.T("未知的錯誤");
                    StatusText = L.F("載入失敗: {0}", L.FromEngine(error));
                    AppendLog(StatusText);
                    break;

                case "load_cancelled":
                    IsBusy = false;
                    StatusText = L.T("已取消載入");
                    break;

                case "search_results":
                    OnSearchResults(data);
                    break;

                case "lyrics":
                    Lyrics.Load(data);
                    Lyrics.UpdatePosition(PositionSeconds);
                    break;

                case "lyrics_status":
                    OnLyricsStatus(data);
                    break;

                case "video":
                    OnVideoEvent(data);
                    break;

                case "calibration_progress":
                    IsCalibrating = true;
                    if (data.TryGetProperty("progress", out var cp))
                        CalibrationProgress = cp.GetDouble() * 100;
                    if (data.TryGetProperty("beat", out var cb))
                    {
                        var beat = cb.GetInt32();
                        CalibrationStatus = beat == 0
                            ? L.T("準備…跟著念出來")
                            : L.F("跟著念:{0}", ((beat - 1) % 4) + 1);
                    }
                    break;

                case "calibration_done":
                    OnCalibrationDone(data);
                    break;

                case "calibration_failed":
                    IsCalibrating = false;
                    CalibrationStatus = L.T("校準失敗:")
                        + L.FromEngine(data.TryGetProperty("error", out var ce) ? ce.GetString() : "");
                    break;

                case "tune_progress":
                    IsTuning = true;
                    if (data.TryGetProperty("value", out var tp))
                        TuneProgress = tp.GetDouble() * 100;
                    if (data.TryGetProperty("stage", out var ts))
                        TuneStatus = L.FromEngine(ts.GetString());
                    break;

                case "tune_done":
                    OnTuneDone(data);
                    break;

                case "tune_failed":
                    IsTuning = false;
                    TuneStatus = L.T("調校失敗:")
                        + L.FromEngine(data.TryGetProperty("error", out var te) ? te.GetString() : "");
                    break;

                case "search_failed":
                    IsSearching = false;
                    var reason = data.TryGetProperty("error", out var se) ? se.GetString() : "";
                    SearchHint = L.F("搜尋失敗:{0}", L.FromEngine(reason));
                    StatusText = L.T("搜尋失敗");
                    break;

                case "track_finished":
                    // 單曲循環由引擎自己處理(Loop 旗標),這裡只管歌單推進。
                    // 兩者都開時以引擎的單曲循環優先,不會跳走。
                    // 只有正在播的是歌單裡的歌才往下推。直接點搜尋結果聽的那首播完,
                    // 不該突然跳去播歌單的第一首。
                    // 手機:下一首還在解碼時,舊的那首剛好播完,不能再往下跳一首
                    // (引擎忙碌中會拒絕載入,歌單位置卻已經移走了)
                    if (AutoAdvance && !Loop && Playlist.Count > 1
                        && CurrentPlaylistIndex >= 0
                        && !(IsBusy && Platform.Capabilities.IsMobile))
                    {
                        StatusText = L.T("播放結束 —— 換下一首");
                        Advance(1);
                    }
                    else
                    {
                        StatusText = L.T("播放結束");
                    }
                    break;

                case "log":
                    if (data.TryGetProperty("message", out var message))
                        AppendLog(message.GetString() ?? "");
                    break;
            }
        }

        private void UpdateMeters(JsonElement data)
        {
            if (data.ValueKind != JsonValueKind.Object) return;
            if (data.TryGetProperty("music_in", out var a)) MusicInMeter.Update(a);
            if (data.TryGetProperty("music_out", out var b)) MusicOutMeter.Update(b);
            if (data.TryGetProperty("mic_in", out var c)) MicInMeter.Update(c);
            if (data.TryGetProperty("mic_out", out var d)) MicOutMeter.Update(d);
            if (data.TryGetProperty("hp_out", out var e)) HeadphoneMeter.Update(e);
            if (data.TryGetProperty("vc_out", out var f)) VirtualMeter.Update(f);
        }

        private void OnLyricsStatus(JsonElement data)
        {
            var state = data.TryGetProperty("state", out var s) ? s.GetString() : "";
            var reason = data.TryGetProperty("reason", out var r) ? r.GetString() : "";

            switch (state)
            {
                case "searching":
                    Lyrics.Clear();
                    Lyrics.IsWorking = true;
                    Lyrics.Status = L.T("尋找歌詞中…");
                    break;

                case "none":
                    Lyrics.IsWorking = false;
                    Lyrics.Status = string.IsNullOrEmpty(reason) ? L.T("找不到歌詞") : L.FromEngine(reason);
                    // 這次沒抓到,但清單要更新 —— 不然使用者連「有哪些語言」
                    // 都看不到,也就無從換起。
                    Lyrics.SetLanguages(data, "");
                    break;

                case "failed":
                    Lyrics.IsWorking = false;
                    Lyrics.Status = L.F("歌詞取得失敗:{0}", L.FromEngine(reason));
                    break;
            }
        }

        private void OnTuneDone(JsonElement data)
        {
            IsTuning = false;
            TuneProgress = 100;

            if (!data.TryGetProperty("best", out var best)
                || best.ValueKind != JsonValueKind.Object)
            {
                TuneStatus = L.T("找不到可用的設定 —— 所有組合都掉幀或無法開啟");
                return;
            }

            var latency = best.TryGetProperty("monitor_ms", out var m) ? m.GetDouble() : 0;
            var exclusive = best.TryGetProperty("exclusive", out var x) && x.GetBoolean();
            var block = best.TryGetProperty("blocksize", out var b) ? b.GetInt32() : 0;
            var met = data.TryGetProperty("met_target", out var mt) && mt.GetBoolean();

            var mode = exclusive ? L.T("獨佔模式") : L.T("共享模式");
            TuneStatus = met
                ? L.F("已套用:{0} · {1} 取樣 → 耳返 {2:0.#} ms", mode, block, latency)
                : L.F("最佳僅能到 {0:0.#} ms({1} · {2} 取樣)。", latency, mode, block)
                  + (exclusive ? "" : L.T("開啟獨佔模式可再大幅降低。"));

            AppendLog(TuneStatus);
            // 引擎已經套用設定,把 UI 的顯示同步過來
            _ = SyncTunedSettingsAsync();
        }

        private async Task SyncTunedSettingsAsync()
        {
            try
            {
                await LoadStatusAsync();
                // 同步過程不會觸發推送,調出來的結果要自己記下來,否則重開就沒了
                _uiSettings.ExclusiveMode = ExclusiveMode;
                _uiSettings.BlockSize =
                    BlockSizeValues[Math.Clamp(BlockSizeIndex, 0, BlockSizeValues.Length - 1)];
                _uiSettings.Save();
            }
            catch (Exception ex)
            {
                AppendLog($"get_status: {ex.Message}");
            }
        }

        private void OnSearchResults(JsonElement data)
        {
            IsSearching = false;
            var query = data.TryGetProperty("query", out var q) ? q.GetString() : "";

            IsShowingLibrary = false;
            FillResults(data);
            SearchHint = SearchResults.Count > 0
                ? L.F("「{0}」找到 {1} 首 —— 點一下就載入", query, SearchResults.Count)
                : L.F("「{0}」沒有找到結果", query);
            StatusText = SearchResults.Count > 0 ? L.T("請選擇一首") : L.T("沒有搜尋結果");
        }

        private void OnMediaLoaded(JsonElement data)
        {
            // 剛下載的歌要出現在本機清單裡(正在看搜尋結果時不動它)
            _ = ShowLibraryAsync();
            IsBusy = false;
            NeedsReload = false;
            if (data.TryGetProperty("media", out var media))
            {
                TrackTitle = media.TryGetProperty("title", out var title)
                    ? title.GetString() ?? L.T("(無標題)") : L.T("(無標題)");
                if (media.TryGetProperty("duration", out var duration))
                    DurationSeconds = duration.GetDouble();
            }
            if (data.TryGetProperty("player", out var player)) ApplyPlayerState(player);
            WaveformPeaks = null;
            WaveformVocalPeaks = null;
            if (data.TryGetProperty("waveform", out var waveform))
            {
                WaveformPeaks = ReadPeaks(waveform, "mix");
                WaveformVocalPeaks = ReadPeaks(waveform, "vocals");
            }
            StatusText = L.T("音源已就緒");
            AppendLog(L.F("已載入: {0}", TrackTitle));
            PrefetchNext();
        }

        private static byte[]? ReadPeaks(JsonElement waveform, string name)
        {
            if (!waveform.TryGetProperty(name, out var array)
                || array.ValueKind != JsonValueKind.Array)
                return null;
            var peaks = new byte[array.GetArrayLength()];
            var i = 0;
            foreach (var item in array.EnumerateArray())
                peaks[i++] = (byte)Math.Clamp(item.GetInt32(), 0, 255);
            return peaks.Length > 0 ? peaks : null;
        }

        private void OnDisconnected(Exception? error)
        {
            Dispatcher.UIThread.Post(() =>
            {
                IsConnected = false;
                IsAudioRunning = false;
                // 引擎不會再送完成事件,進行中的指示要自己收掉,否則永遠轉下去
                IsBusy = false;
                IsSearching = false;
                IsTuning = false;
                IsCalibrating = false;
                Lyrics.IsWorking = false;
                IsVideoLoading = false;
                StatusText = L.T("與引擎的連線中斷");
                AppendLog(error?.Message ?? L.T("引擎已關閉。"));
                CanRetryEngine = false;
                EngineProblemDetail = error?.Message ?? "";
                EngineProblem = L.T("與音訊引擎的連線中斷了。請關閉 KTISV 再重新開啟。");
            });
        }

        // ── 指令 ────────────────────────────────────────────────────────
        [RelayCommand]
        private async Task RefreshDevicesAsync()
        {
            // 這個指令綁在「重新掃描裝置」「重新偵測」按鈕上。AsyncRelayCommand 預設會把
            // 未處理的例外丟回 UI 執行緒 —— 引擎還沒連上或已經斷線時按一下,整個程式就崩潰。
            DeviceList devices;
            try
            {
                var result = await _client.CallAsync("get_devices", new { refresh = true });
                devices = result.Deserialize<DeviceList>() ?? new DeviceList();
            }
            catch (Exception ex)
            {
                AppendLog($"get_devices: {ex.Message}");
                StatusText = L.F("無法取得裝置清單:{0}", ex.Message);
                return;
            }

            _suppressPush = true;
            try
            {
                var previousHeadphone = HeadphoneDevice;
                var previousVirtual = VirtualDevice;
                var previousMic = MicDevice;
                // 上次清單裡有裝置可選、使用者卻停在「(不使用)」= 刻意的,重掃不能改掉。
                var keepNoHeadphone = previousHeadphone?.Index < 0 && OutputDevices.Count > 1;
                var keepNoVirtual = previousVirtual?.Index < 0 && HasVirtualOutput
                    && OutputDevices.Count > 1;
                var keepNoMic = previousMic?.Index < 0 && InputDevices.Count > 1;

                OutputDevices.Clear();
                OutputDevices.Add(AudioDevice.None);
                foreach (var device in devices.Outputs) OutputDevices.Add(device);

                InputDevices.Clear();
                InputDevices.Add(AudioDevice.None);
                foreach (var device in devices.Inputs) InputDevices.Add(device);

                HasVirtualOutput = devices.HasVirtualOutput;
                HasVirtualInput = devices.HasVirtualInput;
                VirtualFamilies = devices.VirtualFamilies is { Length: > 0 } f
                    ? L.List(f) : "";
                // 只有真的接上時,引擎才會把自己的麥克風列進輸出(host API 是 "KTISV")
                _hasOwnMic = devices.Outputs.Any(d => d.HostApi == "KTISV");
                _hasVbCable = devices.VirtualFamilies?.Contains("VB-CABLE") == true;
                _devicesKnown = true;
                OnPropertyChanged(nameof(VirtualStatusText));
                RaiseVirtualMicState();

                HeadphoneDevice = (keepNoHeadphone ? AudioDevice.None : null)
                    ?? PickSame(OutputDevices, previousHeadphone)
                    ?? devices.Outputs.FirstOrDefault(d => d.IsDefault && !d.IsVirtual)
                    ?? devices.Outputs.FirstOrDefault(d => !d.IsVirtual)
                    ?? AudioDevice.None;

                VirtualDevice = (keepNoVirtual ? AudioDevice.None : null)
                    ?? PickSame(OutputDevices, previousVirtual)
                    ?? (devices.SuggestedVirtual is { } suggested
                        ? OutputDevices.FirstOrDefault(d => d.Index == suggested)
                        : null)
                    ?? AudioDevice.None;

                MicDevice = (keepNoMic ? AudioDevice.None : null)
                    ?? PickSame(InputDevices, previousMic)
                    ?? devices.Inputs.FirstOrDefault(d => d.IsDefault)
                    ?? devices.Inputs.FirstOrDefault()
                    ?? AudioDevice.None;
            }
            finally
            {
                _suppressPush = false;
            }
            PushDevices();
        }

        private static AudioDevice? Pick(IEnumerable<AudioDevice> devices, int index) =>
            index < 0 ? null : devices.FirstOrDefault(d => d.Index == index);

        /// <summary>
        /// 重掃後找回同一個裝置。編號是當下列舉的順序,插拔就會整排位移,
        /// 所以認名稱(與 host API);同名的有好幾個時才用原編號分辨。
        /// </summary>
        private static AudioDevice? PickSame(IEnumerable<AudioDevice> devices, AudioDevice? previous)
        {
            if (previous is null || previous.Index < 0) return null;
            var same = devices.Where(d => d.Index >= 0 && d.Name == previous.Name
                                          && d.HostApi == previous.HostApi).ToList();
            return same.FirstOrDefault(d => d.Index == previous.Index) ?? same.FirstOrDefault();
        }

        // ── 首次啟動精靈 ────────────────────────────────────────────────

        /// <summary>沒有虛擬麥克風、且使用者沒說過「略過」時,自動顯示引導。</summary>
        private void EvaluateSetupState()
        {
            _driverInstaller.Refresh();
            CanInstallBundledDriver = _driverInstaller.CanInstall;

            if (VirtualMicReady)
            {
                if (!_uiSettings.SetupCompleted)
                {
                    _uiSettings.SetupCompleted = true;
                    _uiSettings.Save();
                }
                return;
            }

            // 初始設定裡就有虛擬麥克風這一步;走過的人之後從設定頁進來
        }

        [RelayCommand]
        private void OpenSetupWizard()
        {
            SetupFailed = false;
            SetupMessage = "";
            _driverInstaller.Refresh();
            CanInstallBundledDriver = _driverInstaller.CanInstall;
            WizardStep = VirtualMicStep;
            ShowSetupWizard = true;
        }

        /// <summary>使用者自行裝好驅動後按這個 —— 重新掃描裝置。</summary>
        [RelayCommand]
        private async Task RecheckDevicesAsync()
        {
            SetupMessage = L.T("重新掃描裝置…");
            SetupFailed = false;
            await RefreshDevicesAsync();
            string? reason = null;
            if (NeedsVirtualMic)
            {
                // 元件裝了但麥克風沒接上(例如剛重裝完):請引擎再接一次
                reason = await AttachVirtualMicAsync();
                if (reason is null) await RefreshDevicesAsync();
            }

            if (VirtualMicReady)
            {
                SetupMessage = L.F("找到了:{0}", VirtualFamilies);
                _uiSettings.SetupCompleted = true;
                _uiSettings.Save();
            }
            else
            {
                SetupFailed = true;
                SetupMessage = reason
                    ?? L.T("還是沒有偵測到虛擬麥克風。剛裝好的驅動可能需要重新開機才會出現。");
            }
        }

        // ── 平台 ────────────────────────────────────────────────────────
        // 虛擬麥克風在三個平台的取得方式完全不同(見 engine 的 virtual_device.py):
        // Windows 裝一次元件之後由引擎接上、Linux 由引擎在執行時建立、macOS 安裝 BlackHole。

        public bool IsWindowsPlatform => OperatingSystem.IsWindows();
        public bool IsLinuxPlatform => OperatingSystem.IsLinux();
        public bool IsMacPlatform => OperatingSystem.IsMacOS();
        public string MacInstallCommand => "brew install blackhole-2ch";

        /// <summary>
        /// Windows:請引擎接上虛擬麥克風。
        /// 回傳失敗原因;已接上或還沒裝元件都回傳 null。
        /// </summary>
        private async Task<string?> AttachVirtualMicAsync()
        {
            try
            {
                var result = await _client.CallAsync("virtual_device", new { action = "create" });
                if (result.TryGetProperty("ok", out var ok) && ok.GetBoolean()) return null;
                var installed = result.TryGetProperty("driver_installed", out var flag)
                    && flag.GetBoolean();
                return installed && result.TryGetProperty("message", out var text)
                    ? L.FromEngine(text.GetString()) : null;
            }
            catch (Exception ex)
            {
                AppendLog($"virtual_device: {ex.Message}");
                return null;
            }
        }

        /// <summary>Linux:請引擎用 pactl 建立虛擬喇叭與虛擬麥克風。</summary>
        [RelayCommand]
        private async Task CreateVirtualDevicesAsync()
        {
            IsInstallingDriver = true;
            SetupFailed = false;
            SetupMessage = L.T("正在建立虛擬喇叭與虛擬麥克風…");
            try
            {
                var result = await _client.CallAsync("virtual_device", new { action = "create" });
                var ok = result.TryGetProperty("ok", out var flag) && flag.GetBoolean();
                if (!ok)
                {
                    var reason = result.TryGetProperty("message", out var text)
                        ? text.GetString() : null;
                    SetupFailed = true;
                    SetupMessage = L.FromEngine(reason);
                    return;
                }
            }
            catch (Exception ex)
            {
                SetupFailed = true;
                SetupMessage = L.F("建立失敗:{0}", ex.Message);
                return;
            }
            finally
            {
                IsInstallingDriver = false;
            }
            await RecheckDevicesAsync();
        }

        [RelayCommand]
        private async Task InstallDriverAsync()
        {
            IsInstallingDriver = true;
            SetupFailed = false;
            SetupMessage = L.T("正在安裝虛擬麥克風元件,約需一分鐘…請在 UAC 對話框按「是」。");

            try
            {
                var result = await _driverInstaller.InstallAsync();
                if (!string.IsNullOrWhiteSpace(result.Log))
                    foreach (var line in result.Log.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                        AppendLog($"[driver] {line.TrimEnd()}");

                SetupMessage = result.Message;
                // 「要重開機」不是失敗,只是還沒做完
                SetupFailed = !result.Success
                    && result.ExitCode != DriverInstaller.ExitRebootRequired;
                if (!result.Success) return;

                var reason = await AttachVirtualMicAsync();
                await RefreshDevicesAsync();
                if (reason is null && _hasOwnMic)
                {
                    _uiSettings.SetupCompleted = true;
                    _uiSettings.Save();
                    SetupMessage = L.T("完成!Discord 的輸入裝置請選「KTISV Virtual Mic」。");
                }
                else
                {
                    SetupMessage = reason
                        ?? L.T("元件已安裝,但麥克風還沒出現 —— 通常重新開機後就會好。");
                }
            }
            catch (Exception ex)
            {
                SetupFailed = true;
                SetupMessage = L.F("安裝失敗:{0}", ex.Message);
                AppendLog(L.F("驅動安裝例外:{0}", ex));
            }
            finally
            {
                IsInstallingDriver = false;
            }
        }

        /// <summary>用預設瀏覽器開啟連結(驅動下載頁)。</summary>
        [RelayCommand]
        private void OpenUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url) || OperatingSystem.IsIOS()) return;
            try
            {
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppendLog(L.F("無法開啟連結:{0}", ex.Message));
            }
        }

        [RelayCommand]
        private async Task ToggleAudioAsync()
        {
            if (IsAudioRunning)
            {
                await SafeCallAsync("engine_stop");
                IsAudioRunning = false;
                StatusText = L.T("音訊已停止");
                foreach (var meter in AllMeters()) meter.Reset();
            }
            else
            {
                if ((HeadphoneDevice?.Index ?? -1) < 0 && (VirtualDevice?.Index ?? -1) < 0)
                {
                    StatusText = L.T("請至少選一個輸出裝置");
                    return;
                }
                var ok = await SafeCallAsync("engine_start");
                IsAudioRunning = ok;
                StatusText = ok ? L.T("音訊執行中") : L.T("無法啟動音訊");
            }
        }

        /// <summary>
        /// 「載入」是一個入口:貼網址或檔案路徑就直接載入,
        /// 打關鍵字就當成搜尋並列出候選讓使用者挑。
        /// </summary>
        [RelayCommand]
        private async Task LoadSourceAsync()
        {
            var input = (SourceInput ?? "").Trim();
            if (string.IsNullOrEmpty(input))
            {
                StatusText = L.T("請輸入歌名關鍵字、YouTube 網址,或選擇本機檔案");
                return;
            }

            if (LooksLikeUrl(input) || File.Exists(input))
            {
                await LoadUrlAsync(input);
                return;
            }

            await SearchAsync(input);
        }

        private async Task LoadUrlAsync(string source)
        {
            IsBusy = true;
            Progress = 0;
            StatusText = L.T("處理中…");
            if (!await SafeCallAsync("load", new { source, autoplay = true }))
                IsBusy = false;
        }

        [RelayCommand]
        private async Task SearchAsync(string? query = null)
        {
            query = (query ?? SourceInput ?? "").Trim();
            if (string.IsNullOrEmpty(query))
            {
                StatusText = L.T("請輸入要搜尋的關鍵字");
                return;
            }

            ResetResults();
            IsSearching = true;
            SearchHint = L.F("搜尋「{0}」…", query);
            StatusText = L.T("搜尋中…");
            if (!await SafeCallAsync("search", new { query, limit = 20 }))
            {
                IsSearching = false;
                SearchHint = "";
            }
        }

        private static bool LooksLikeUrl(string text) =>
            Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        [RelayCommand]
        private async Task BrowseAsync()
        {
            if (PickAudioFileAsync is null) return;
            string? path;
            try
            {
                path = await PickAudioFileAsync();
            }
            catch (Exception ex)
            {
                // 檔案對話框是系統元件,失敗不該讓整個程式結束
                AppendLog(ex.Message);
                StatusText = ex.Message;
                return;
            }
            if (!string.IsNullOrEmpty(path))
            {
                SourceInput = path;
                await LoadSourceAsync();
            }
        }

        [RelayCommand]
        private async Task CancelLoadAsync() => await SafeCallAsync("cancel_load");

        [RelayCommand]
        private async Task PlayPauseAsync() => await SafeCallAsync("transport", new { action = "toggle" });

        [RelayCommand]
        private async Task StopAsync() => await SafeCallAsync("transport", new { action = "stop" });

        [RelayCommand]
        private async Task ProbeDemucsAsync()
        {
            DemucsStatus = L.T("偵測中…");
            try
            {
                var result = await _client.CallAsync("demucs_probe");
                if (result.TryGetProperty("available", out var available) && available.GetBoolean())
                {
                    var torch = result.GetProperty("torch").GetString();
                    var cuda = result.TryGetProperty("cuda", out var c) && c.GetBoolean();
                    DemucsStatus = L.F("可用 · torch {0} · {1}", torch, (cuda ? L.T("GPU 加速") : "CPU"));
                }
                else
                {
                    var reason = result.TryGetProperty("reason", out var r) ? r.GetString() : "";
                    DemucsStatus = L.F("未安裝 —— {0}", L.FromEngine(reason));
                }
            }
            catch (Exception ex)
            {
                DemucsStatus = L.F("偵測失敗: {0}", ex.Message);
            }
        }

        [RelayCommand]
        private async Task SaveSettingsAsync()
        {
            // 推桿是 40 ms 收斂一批,剛拖完就按儲存的話最後一格可能還在排隊
            _sender?.Flush();
            if (await SafeCallAsync("save_settings")) StatusText = L.T("設定已儲存");
        }

        [RelayCommand]
        private void ClearLog() => LogLines.Clear();

        private async Task<bool> SafeCallAsync(string command, object? args = null)
        {
            try
            {
                var result = await _client.CallAsync(command, args);
                if (command is "engine_start" or "engine_stop" or "engine_restart")
                    ApplyStatus(result);
                return true;
            }
            catch (Exception ex)
            {
                AppendLog($"{command}: {ex.Message}");
                StatusText = ex.Message;
                return false;
            }
        }

        private IEnumerable<MeterViewModel> AllMeters()
        {
            yield return MusicInMeter;
            yield return MusicOutMeter;
            yield return MicInMeter;
            yield return MicOutMeter;
            yield return HeadphoneMeter;
            yield return VirtualMeter;
        }

        private void AppendLog(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            LogLines.Add($"[{DateTime.Now:HH:mm:ss}] {message}");
            while (LogLines.Count > 300) LogLines.RemoveAt(0);
        }

        private static string FormatTime(double seconds)
        {
            if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
            var span = TimeSpan.FromSeconds(seconds);
            return span.TotalHours >= 1
                ? span.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
                : span.ToString(@"m\:ss", CultureInfo.InvariantCulture);
        }

        public async ValueTask DisposeAsync()
        {
            Localization.LanguageChanged -= RefreshLanguage;
            _client.Disconnected -= OnDisconnected;
            try
            {
                _sender?.Dispose();
                // 引擎卡住時不能無限等下去,否則視窗關了行程還留著
                if (IsConnected)
                    await _client.CallAsync("shutdown").WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception)
            {
                // 引擎可能已經先走了
            }

            try
            {
                await _client.DisposeAsync();
            }
            catch (Exception)
            {
                // 連線收尾失敗不能擋住下面的行程回收
            }
            finally
            {
                _host.Dispose();
            }
        }
    }
}
