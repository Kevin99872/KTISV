using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media.Transformation;
using Avalonia.Platform.Storage;
using KTISV.ViewModels;
using L = KTISV.Services.Localization;

namespace KTISV.Views
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();

            // 拖動音軌時要先停止引擎回填位置,否則游標會被拉回去
            SeekBar.SeekStarted += (_, _) => ViewModel?.BeginSeek();
            SeekBar.SeekCompleted += (_, _) => ViewModel?.EndSeek();
        }

        /// <summary>導覽列一格的高度,要和 Shared.axaml 的 ListBox.nav 一致。</summary>
        private const double NavItemHeight = 46;

        private MainWindowViewModel? _observed;

        private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName)
                || e.PropertyName == nameof(MainWindowViewModel.SelectedTabIndex))
            {
                // 和 PageHost 一樣等新頁面排版完再動,兩邊同時起步
                if (_observed?.MotionEnabled == true)
                    RequestAnimationFrame(_ => RequestAnimationFrame(_ => MoveNavIndicator(animate: true)));
                else
                    MoveNavIndicator(animate: false);
            }
        }

        /// <summary>選取框滑到目前那一項。只動位移,不觸發版面重排。</summary>
        private void MoveNavIndicator(bool animate)
        {
            NavIndicator.Transitions = animate
                ? [new TransformOperationsTransition
                    {
                        Property = RenderTransformProperty,
                        Duration = TimeSpan.FromMilliseconds(280),
                        Easing = new CubicEaseOut(),
                    }]
                : null;
            var y = (_observed?.SelectedTabIndex ?? 0) * NavItemHeight;
            NavIndicator.RenderTransform = TransformOperations.Parse(
                string.Create(CultureInfo.InvariantCulture, $"translateY({y}px)"));
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == WindowStateProperty && ViewModel is { } viewModel)
                viewModel.IsWindowShown = WindowState != WindowState.Minimized;
            else if (change.Property == IsActiveProperty && ViewModel is { } model)
                model.IsWindowFocused = IsActive;
        }

        private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

        protected override void OnDataContextChanged(System.EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (ViewModel is { } viewModel)
                viewModel.PickAudioFileAsync = PickAudioFileAsync;

            if (_observed is not null) _observed.PropertyChanged -= OnViewModelChanged;
            _observed = ViewModel;
            if (_observed is not null) _observed.PropertyChanged += OnViewModelChanged;
            MoveNavIndicator(animate: false);
        }

        private async Task<string?> PickAudioFileAsync()
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("選擇音訊或影片檔"),
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType(L.T("音訊 / 影片"))
                    {
                        Patterns = ["*.mp3", "*.m4a", "*.wav", "*.flac", "*.ogg", "*.opus",
                                    "*.aac", "*.wma", "*.mp4", "*.mkv", "*.webm", "*.mov"],
                    },
                    new FilePickerFileType(L.T("所有檔案")) { Patterns = ["*"] },
                ],
            });

            return files.FirstOrDefault()?.TryGetLocalPath();
        }
    }
}
