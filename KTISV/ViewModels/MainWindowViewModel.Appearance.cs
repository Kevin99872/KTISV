using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KTISV.Services;
using L = KTISV.Services.Localization;

namespace KTISV.ViewModels
{
    /// <summary>外觀設定。值存在 ui-settings.json,改了立刻套用。</summary>
    public sealed partial class MainWindowViewModel
    {
        public ObservableCollection<string> ThemeModes { get; } = new(ThemeModeNames());
        public ObservableCollection<string> Tones { get; } = new(ToneNames());
        public ObservableCollection<string> CornerStyles { get; } = new(CornerNames());
        public ObservableCollection<string> Densities { get; } = new(DensityNames());
        public ObservableCollection<string> UiScales { get; } = new(["90%", "100%", "110%", "125%"]);
        public string[] AccentColors => AppTheme.Accents;

        private static string[] ThemeModeNames() => [L.T("跟隨系統"), L.T("深色"), L.T("淺色")];
        private static string[] ToneNames() => [L.T("石墨灰"), L.T("純黑"), L.T("午夜藍")];
        private static string[] CornerNames() => [L.T("直角"), L.T("標準"), L.T("圓潤")];
        private static string[] DensityNames() => [L.T("緊湊"), L.T("標準"), L.T("寬鬆")];

        private bool _blankSelection;

        // 下拉選單重設項目時會短暫寫回 -1,不能存進設定檔
        public int ThemeModeIndex
        {
            get => _blankSelection ? -1 : _uiSettings.Theme;
            set => SetAppearance(_uiSettings.Theme, value, v => _uiSettings.Theme = v);
        }

        public int ToneIndex
        {
            get => _blankSelection ? -1 : _uiSettings.Tone;
            set => SetAppearance(_uiSettings.Tone, value, v => _uiSettings.Tone = v);
        }

        public int AccentIndex
        {
            get => _blankSelection ? -1 : _uiSettings.Accent;
            set => SetAppearance(_uiSettings.Accent, value, v => _uiSettings.Accent = v);
        }

        public int CornerIndex
        {
            get => _blankSelection ? -1 : _uiSettings.Corners;
            set => SetAppearance(_uiSettings.Corners, value, v => _uiSettings.Corners = v);
        }

        public int DensityIndex
        {
            get => _blankSelection ? -1 : _uiSettings.Density;
            set => SetAppearance(_uiSettings.Density, value, v => _uiSettings.Density = v);
        }

        public int UiScaleIndex
        {
            get => _blankSelection ? -1 : _uiSettings.Scale;
            set => SetAppearance(_uiSettings.Scale, value, v => _uiSettings.Scale = v);
        }

        /// <summary>淺色模式只有一種底色,色調選單停用。</summary>
        public bool CanPickTone => _uiSettings.Theme != 2;

        public ITransform UiTransform
        {
            get
            {
                var scale = AppTheme.Scales[System.Math.Clamp(_uiSettings.Scale, 0, AppTheme.Scales.Length - 1)];
                return new ScaleTransform(scale, scale);
            }
        }

        private void SetAppearance(int current, int value, System.Action<int> store)
        {
            if (value < 0 || value == current || _suppressPush) return;
            store(value);
            SaveAppearance();
        }

        private void SaveAppearance()
        {
            _uiSettings.Save();
            AppTheme.Apply(_uiSettings);
            RaiseAppearanceChanged();
        }

        private void RaiseAppearanceChanged()
        {
            OnPropertyChanged(nameof(ThemeModeIndex));
            OnPropertyChanged(nameof(ToneIndex));
            OnPropertyChanged(nameof(AccentIndex));
            OnPropertyChanged(nameof(CornerIndex));
            OnPropertyChanged(nameof(DensityIndex));
            OnPropertyChanged(nameof(UiScaleIndex));
            OnPropertyChanged(nameof(CanPickTone));
            OnPropertyChanged(nameof(UiTransform));
        }

        private void RelabelAppearance()
        {
            foreach (var (items, names) in new[]
                     {
                         (ThemeModes, ThemeModeNames()), (Tones, ToneNames()),
                         (CornerStyles, CornerNames()), (Densities, DensityNames()),
                     })
                for (var i = 0; i < names.Length; i++) items[i] = names[i];

            // 換掉項目後下拉選單會清空選取,但綁定值沒變就不會重新套用;先回報 -1 再回報原值
            _blankSelection = true;
            RaiseAppearanceChanged();
            _blankSelection = false;
            RaiseAppearanceChanged();
        }

        [RelayCommand]
        private void ResetAppearance()
        {
            var defaults = new UiSettings();
            _uiSettings.Theme = defaults.Theme;
            _uiSettings.Tone = defaults.Tone;
            _uiSettings.Accent = defaults.Accent;
            _uiSettings.Corners = defaults.Corners;
            _uiSettings.Density = defaults.Density;
            _uiSettings.Scale = defaults.Scale;
            SaveAppearance();
        }
    }
}
