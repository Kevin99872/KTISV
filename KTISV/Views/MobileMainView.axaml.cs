using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using KTISV.Models;
using KTISV.ViewModels;
using L = KTISV.Services.Localization;

namespace KTISV.Views
{
    /// <summary>手機版的主畫面。與 <see cref="MainWindow"/> 共用 ViewModel。</summary>
    public partial class MobileMainView : UserControl
    {
        public MobileMainView()
        {
            InitializeComponent();
            SeekBar.SeekStarted += (_, _) => ViewModel?.BeginSeek();
            SeekBar.SeekCompleted += (_, _) => ViewModel?.EndSeek();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            MobileNotices.Changed += OnNoticesChanged;
            L.LanguageChanged += OnNoticesChanged;
            ShowNotice();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            MobileNotices.Changed -= OnNoticesChanged;
            L.LanguageChanged -= OnNoticesChanged;
            base.OnDetachedFromVisualTree(e);
        }

        private void OnNoticesChanged() => Dispatcher.UIThread.Post(ShowNotice);

        private void ShowNotice()
        {
            var notice = MobileNotices.Current;
            NoticeBar.IsVisible = notice is not null;
            if (notice is null) return;
            NoticeText.Text = L.T(notice.Message);
            NoticeButton.IsVisible = notice.Action is not null && notice.ActionText is not null;
            NoticeButton.Content = notice.ActionText is { } text ? L.T(text) : null;
        }

        private void OnNoticeClick(object? sender, RoutedEventArgs e) => MobileNotices.Current?.Action?.Invoke();

        private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (ViewModel is { } viewModel)
            {
                viewModel.PickAudioFileAsync = PickAudioFileAsync;
                viewModel.PickPlaylistFilesAsync = PickPlaylistFilesAsync;
            }
        }

        /// <summary>挑檔與複製進行中。同時只做一件,清暫存區時才不會刪到另一邊剛複製好的檔案。</summary>
        private bool _picking;

        private static readonly string CacheRoot = Path.Combine(Path.GetTempPath(), "ktisv-picked");

        /// <summary>
        /// 手機的檔案選擇器給的不是一般檔案路徑,一律趁選到的物件還在時複製進自己的暫存區。
        /// iOS:security-scoped URL,存取權綁在那個物件上,轉成路徑或字串就丟了,
        /// 「檔案」App 裡(iCloud、其他 App)的檔案會打不開。
        /// Android:content:// URI,ViewModel 只認得網址與實際存在的檔案,其他字串會被當成搜尋關鍵字。
        /// </summary>
        private async Task<string?> PickAudioFileAsync()
        {
            if (_picking) return null;
            _picking = true;
            try
            {
                var files = await OpenPickerAsync(multiple: false);
                if (files.Count == 0) return null;
                using var file = files[0];
                PruneCache();
                var path = await CopyToCacheAsync(file);
                ViewModel?.LeavePlaylist();
                return path;
            }
            finally
            {
                _picking = false;
            }
        }

        private async Task<(IReadOnlyList<SearchResult> Items, int Failed)> PickPlaylistFilesAsync()
        {
            var items = new List<SearchResult>();
            var failed = 0;
            if (_picking || ViewModel is not { } viewModel) return (items, failed);
            _picking = true;
            try
            {
                var files = await OpenPickerAsync(multiple: true);
                if (files.Count == 0) return (items, failed);
                PruneCache();
                viewModel.StatusText = L.T("正在複製檔案…");
                foreach (var file in files)
                {
                    using (file)
                    {
                        try
                        {
                            var id = file.Path.ToString();
                            var existing = viewModel.Playlist.Concat(items).FirstOrDefault(t => t.VideoId == id);
                            if (existing is not null) { items.Add(existing); continue; }

                            var path = await CopyToCacheAsync(file);
                            items.Add(new SearchResult
                            {
                                Url = path,
                                Title = Path.GetFileNameWithoutExtension(path),
                                VideoId = id,
                            });
                        }
                        // 一個檔案讀不到(雲端離線、已刪除)不該讓其他的跟著沒加進去
                        catch (Exception) { failed++; }
                    }
                }
                return (items.Distinct().ToList(), failed);
            }
            finally
            {
                _picking = false;
            }
        }

        private async Task<IReadOnlyList<IStorageFile>> OpenPickerAsync(bool multiple)
        {
            var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (provider is null) return [];

            return await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("選擇音訊或影片檔"),
                AllowMultiple = multiple,
                FileTypeFilter = [FilePickerFileTypes.All],
            });
        }

        /// <summary>
        /// 丟掉沒人用的舊副本,不然暫存區只增不減。歌單裡的與目前載入中的要留著:
        /// 播到它時才解碼。歌單不存檔,所以上次執行留下的副本在第一次挑檔時就清掉。
        /// </summary>
        private void PruneCache()
        {
            if (ViewModel is not { } viewModel || !Directory.Exists(CacheRoot)) return;
            var keep = viewModel.Playlist.Select(t => t.Url).Append(viewModel.SourceInput)
                .Select(Path.GetDirectoryName).ToHashSet();
            try
            {
                foreach (var folder in Directory.GetDirectories(CacheRoot))
                    if (!keep.Contains(folder)) Directory.Delete(folder, recursive: true);
                foreach (var stray in Directory.GetFiles(CacheRoot))
                    File.Delete(stray);
            }
            catch (Exception) { /* 刪不掉不影響這次挑檔 */ }
        }

        private static async Task<string> CopyToCacheAsync(IStorageFile file)
        {
            // 每個檔案自己一個資料夾:檔名會變成歌名所以沿用原名,同名的兩首也不會互相覆蓋
            var folder = Path.Combine(CacheRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);

            // 雲端來源偶爾給不出名字;太長的名字超過檔案系統的上限(255 位元組)
            var name = Path.GetFileName(file.Name);
            if (string.IsNullOrWhiteSpace(name)) name = "audio";
            var stem = Path.GetFileNameWithoutExtension(name);
            if (stem.Length > 60) name = stem[..60] + Path.GetExtension(name);
            var target = Path.Combine(folder, name);
            try
            {
                await using var source = await file.OpenReadAsync();
                await using var copy = File.Create(target);
                await source.CopyToAsync(copy);
            }
            catch
            {
                try { Directory.Delete(folder, recursive: true); }
                catch (Exception) { /* 下次清暫存區時會帶走 */ }
                throw;
            }
            return target;
        }
    }
}
