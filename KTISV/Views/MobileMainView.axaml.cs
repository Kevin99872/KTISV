using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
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

        private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (ViewModel is { } viewModel)
                viewModel.PickAudioFileAsync = PickAudioFileAsync;
        }

        /// <summary>
        /// 手機的檔案選擇器給的是 content:// 或 security-scoped URL,不是檔案路徑,
        /// 所以不能用 TryGetLocalPath —— 直接把 URI 交給平台的解碼器去開。
        /// </summary>
        private async Task<string?> PickAudioFileAsync()
        {
            var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (provider is null) return null;

            var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("選擇音訊或影片檔"),
                AllowMultiple = false,
                FileTypeFilter = [FilePickerFileTypes.All],
            });

            var file = files.FirstOrDefault();
            if (file is null) return null;
            return file.TryGetLocalPath() ?? file.Path.ToString();
        }
    }
}
