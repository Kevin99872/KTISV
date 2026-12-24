using Avalonia.Controls;
using Avalonia.Interactivity;
using KTISV.ViewModels;

namespace KTISV.Views
{
    public partial class ModelsTab : UserControl
    {
        public ModelsTab() => InitializeComponent();

        protected override void OnLoaded(RoutedEventArgs e)
        {
            // Loaded 時 DataContext 已經繼承進來;掛上視覺樹那一刻還沒有
            base.OnLoaded(e);
            (DataContext as MainWindowViewModel)?.RefreshModelChoicesCommand.Execute(null);
        }
    }
}
