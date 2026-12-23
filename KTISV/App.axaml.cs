using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using KTISV.Services;
using KTISV.ViewModels;
using KTISV.Views;

namespace KTISV
{
    public partial class App : Application
    {
        private MainWindowViewModel? _viewModel;

        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                // 要在建立 ViewModel **之前**:它的欄位初始值就會取字串
                var ui = UiSettings.Load();
                Localization.Current = ui.Language;
                AppTheme.Apply(ui);
                _viewModel = new MainWindowViewModel();
                desktop.MainWindow = new MainWindow { DataContext = _viewModel };

                // 視窗顯示之後再啟動 Python 引擎,才不會卡住開場畫面
                Dispatcher.UIThread.Post(async () => await _viewModel.InitializeAsync(),
                                         DispatcherPriority.Background);

                desktop.ShutdownRequested += async (_, e) =>
                {
                    if (_viewModel is null) return;
                    var viewModel = _viewModel;
                    _viewModel = null;
                    e.Cancel = true;                       // 先讓引擎行程收尾
                    try
                    {
                        await viewModel.DisposeAsync();
                    }
                    finally
                    {
                        desktop.Shutdown();                // 收尾出錯也要能結束程式
                    }
                };
            }

            else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
            {
                // 手機(Android / iOS):沒有視窗,只有一個全螢幕的 View
                var ui = UiSettings.Load();
                Localization.Current = ui.Language;
                AppTheme.Apply(ui);
                _viewModel = new MainWindowViewModel();
                singleView.MainView = new MobileMainView { DataContext = _viewModel };

                Dispatcher.UIThread.Post(async () => await _viewModel.InitializeAsync(),
                                         DispatcherPriority.Background);
            }

            base.OnFrameworkInitializationCompleted();
        }
    }
}
