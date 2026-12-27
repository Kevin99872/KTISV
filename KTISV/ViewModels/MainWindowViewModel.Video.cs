using System;
using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KTISV.Controls;
using L = KTISV.Services.Localization;

namespace KTISV.ViewModels
{
    /// <summary>歌詞下方的影片畫面,以及 YouTube 抓取的偏好設定。</summary>
    public sealed partial class MainWindowViewModel
    {
        private static readonly int[] VideoHeights = [360, 480, 720];
        private static readonly string[] CookieBrowserCodes = ["", "chrome", "edge", "firefox", "brave"];

        public ObservableCollection<string> VideoQualities { get; } = ["360p", "480p", "720p"];
        public ObservableCollection<string> CookieBrowsers { get; } =
            [L.T("不使用"), "Chrome", "Edge", "Firefox", "Brave"];

        [ObservableProperty] private VideoSource? _video;
        [ObservableProperty] private bool _isVideoLoading;
        [ObservableProperty] private double _videoProgress;
        [ObservableProperty] private string _videoStatus = "";
        [ObservableProperty] private string _videoThumbnail = "";
        [ObservableProperty] private string _videoUrl = "";

        public bool HasVideo => Video is not null;
        public bool HasVideoUrl => VideoUrl.Length > 0;

        /// <summary>只有真的看得到畫面時才解碼。</summary>
        public bool IsVideoActive => VideoEnabled && IsWindowShown && SelectedTabIndex == 0 && !ShowSetupWizard;

        partial void OnVideoChanged(VideoSource? value) => OnPropertyChanged(nameof(HasVideo));
        partial void OnVideoUrlChanged(string value) => OnPropertyChanged(nameof(HasVideoUrl));
        partial void OnSelectedTabIndexChanged(int value)
        {
            OnPropertyChanged(nameof(IsVideoActive));
            OnPropertyChanged(nameof(ShowRequiredGate));
        }
        partial void OnShowSetupWizardChanged(bool value) => OnPropertyChanged(nameof(IsVideoActive));

        public bool VideoEnabled
        {
            get => _uiSettings.VideoEnabled;
            set
            {
                if (_uiSettings.VideoEnabled == value) return;
                _uiSettings.VideoEnabled = value;
                SaveYouTubeOptions();
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsVideoActive));
            }
        }

        public int VideoQualityIndex
        {
            get => Math.Clamp(_uiSettings.VideoQuality, 0, VideoHeights.Length - 1);
            set
            {
                if (value < 0 || _uiSettings.VideoQuality == value) return;
                _uiSettings.VideoQuality = value;
                SaveYouTubeOptions();
                OnPropertyChanged();
            }
        }

        public int CookieBrowserIndex
        {
            get => Math.Max(0, Array.IndexOf(CookieBrowserCodes, _uiSettings.CookieBrowser));
            set
            {
                if (value < 0 || value >= CookieBrowserCodes.Length
                    || _uiSettings.CookieBrowser == CookieBrowserCodes[value]) return;
                _uiSettings.CookieBrowser = CookieBrowserCodes[value];
                SaveYouTubeOptions();
                OnPropertyChanged();
            }
        }

        private void SaveYouTubeOptions()
        {
            _uiSettings.Save();
            PushYouTubeOptions();
        }

        private void PushYouTubeOptions()
        {
            if (!IsConnected || !Services.Platform.Capabilities.SupportsHeavyMedia) return;
            _client.Post("set_download_options", new { cookies_from_browser = _uiSettings.CookieBrowser });
            _client.Post("set_video_options", new
            {
                enabled = VideoEnabled,
                height = VideoHeights[VideoQualityIndex],
            });
        }

        private void OnVideoEvent(JsonElement data)
        {
            string Text(string name) =>
                data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

            switch (Text("state"))
            {
                case "loading":
                    Video = null;
                    VideoProgress = 0;
                    VideoUrl = Text("url");
                    VideoThumbnail = Text("thumbnail");
                    IsVideoLoading = true;
                    VideoStatus = L.T("正在準備影片畫面…");
                    break;

                case "progress":
                    if (data.TryGetProperty("value", out var progress)) VideoProgress = progress.GetDouble() * 100;
                    break;

                case "ready":
                    IsVideoLoading = false;
                    VideoStatus = "";
                    int Int(string name) => data.TryGetProperty(name, out var v) ? v.GetInt32() : 0;
                    Video = new VideoSource(Text("path"), Text("ffmpeg"), Int("width"), Int("height"),
                        data.TryGetProperty("fps", out var fps) ? fps.GetDouble() : 0);
                    break;

                case "failed":
                    IsVideoLoading = false;
                    VideoStatus = L.F("沒有影片畫面:{0}", L.FromEngine(Text("reason")));
                    break;

                default:
                    Video = null;
                    IsVideoLoading = false;
                    VideoUrl = "";
                    VideoThumbnail = "";
                    VideoStatus = L.T("這個音源沒有影片畫面");
                    break;
            }
        }

        [RelayCommand]
        private void OpenVideoInBrowser() => OpenUrl(VideoUrl);

        /// <summary>歌單的下一首先抓好,換歌時不必等下載。</summary>
        private void PrefetchNext()
        {
            if (!AutoAdvance || !Services.Platform.Capabilities.SupportsHeavyMedia) return;
            var next = CurrentPlaylistIndex + 1;
            if (next <= 0 || next >= Playlist.Count) return;
            _client.Post("prefetch", new { source = Playlist[next].Url });
        }
    }
}
