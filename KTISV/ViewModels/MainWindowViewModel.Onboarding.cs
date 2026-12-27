using System;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KTISV.Services;
using L = KTISV.Services.Localization;

namespace KTISV.ViewModels
{
    /// <summary>精靈上方進度列的一格。</summary>
    public sealed partial class WizardStepViewModel(int number, string title) : ViewModelBase
    {
        public int Number { get; } = number;
        [ObservableProperty] private string _title = title;
        [ObservableProperty] private bool _isCurrent;
        [ObservableProperty] private bool _isDone;

        public string Badge => IsDone ? "✓" : Number.ToString();
        partial void OnIsDoneChanged(bool value) => OnPropertyChanged(nameof(Badge));
    }

    /// <summary>
    /// 初始設定精靈:一次一步,只能依序往下或往回。
    /// 每一步都是立即生效的設定,所以中途離開也不會弄丟已經選好的東西。
    /// </summary>
    public sealed partial class MainWindowViewModel
    {
        private const int OnboardingVersion = 1;
        private const int VirtualMicStep = 3;

        private static string[] WizardTitles() =>
            [L.T("歡迎"), L.T("外觀"), L.T("聲音裝置"), L.T("虛擬麥克風"), "YouTube", L.T("完成")];

        public ObservableCollection<WizardStepViewModel> WizardSteps { get; } = BuildWizardSteps();

        private static ObservableCollection<WizardStepViewModel> BuildWizardSteps()
        {
            var steps = new ObservableCollection<WizardStepViewModel>();
            foreach (var title in WizardTitles()) steps.Add(new WizardStepViewModel(steps.Count + 1, title));
            steps[0].IsCurrent = true;
            return steps;
        }

        [ObservableProperty] private int _wizardStep;

        /// <summary>完成時順便啟動音訊,接著點歌就會有聲音。</summary>
        [ObservableProperty] private bool _wizardStartsAudio = true;

        public bool CanWizardBack => WizardStep > 0;
        public bool IsWizardLast => WizardStep == WizardSteps.Count - 1;
        public string WizardNextText => WizardStep == 0 ? L.T("開始設定")
            : IsWizardLast ? L.T("開始使用") : L.T("下一步");
        public string WizardProgressText => L.F("第 {0} 步,共 {1} 步", WizardStep + 1, WizardSteps.Count);

        // 完成頁的摘要
        public string SummaryMic => DeviceSummary(MicDevice);
        public string SummaryHeadphone => DeviceSummary(HeadphoneDevice);
        public string SummaryVirtual => VirtualMicReady ? L.T("已就緒") : L.T("尚未安裝");

        /// <summary>虛擬麥克風是必要元件,Windows 上沒偵測到時精靈停在這一步。</summary>
        public bool CanWizardNext => WizardStep != VirtualMicStep || !NeedsVirtualMic;
        public string SummaryVideo => VideoEnabled ? VideoQualities[VideoQualityIndex] : L.T("不顯示");

        private static string DeviceSummary(Models.AudioDevice? device) =>
            device is { Index: >= 0 } ? device.Display : L.T("尚未選擇");

        partial void OnWizardStepChanged(int value)
        {
            for (var i = 0; i < WizardSteps.Count; i++)
            {
                WizardSteps[i].IsCurrent = i == value;
                WizardSteps[i].IsDone = i < value;
            }
            RaiseWizardChanged();
        }

        private void RaiseWizardChanged()
        {
            foreach (var name in new[]
                     {
                         nameof(CanWizardBack), nameof(IsWizardLast), nameof(WizardNextText),
                         nameof(WizardProgressText), nameof(SummaryMic), nameof(SummaryHeadphone),
                         nameof(SummaryVirtual), nameof(SummaryVideo), nameof(CanWizardNext),
                     })
                OnPropertyChanged(name);
        }

        private void RelabelOnboarding()
        {
            var titles = WizardTitles();
            for (var i = 0; i < titles.Length; i++) WizardSteps[i].Title = titles[i];
            var cookie = CookieBrowserIndex;
            CookieBrowsers[0] = L.T("不使用");
            CookieBrowserIndex = cookie;
            OnPropertyChanged(nameof(CookieBrowserIndex));
            RaiseWizardChanged();
        }

        /// <summary>第一次啟動就直接顯示,不等引擎 —— 前兩步用不到引擎,剛好把啟動時間填掉。</summary>
        private void BeginOnboardingIfNeeded()
        {
            if (Platform.Capabilities.IsMobile || _uiSettings.Onboarding >= OnboardingVersion) return;
            ShowSetupWizard = true;
        }

        [RelayCommand]
        private void WizardNext()
        {
            if (!IsWizardLast)
            {
                WizardStep++;
                return;
            }
            FinishOnboarding();
            SelectedTabIndex = 0;
            // 選好的裝置存起來,下次啟動直接沿用
            if (!IsConnected) return;
            _ = SaveSettingsAsync();
            if (WizardStartsAudio && !IsAudioRunning && ((HeadphoneDevice?.Index ?? -1) >= 0 || (VirtualDevice?.Index ?? -1) >= 0))
                _ = ToggleAudioAsync();
        }

        [RelayCommand]
        private void WizardBack()
        {
            if (CanWizardBack) WizardStep--;
        }

        [RelayCommand]
        private void CloseSetupWizard() => FinishOnboarding();

        private void FinishOnboarding()
        {
            _uiSettings.Onboarding = OnboardingVersion;
            _uiSettings.Save();
            ShowSetupWizard = false;
        }

        [RelayCommand]
        private void RestartOnboarding()
        {
            SetupMessage = "";
            SetupFailed = false;
            WizardStep = 0;
            ShowSetupWizard = true;
        }
    }
}
