using Avalonia;
using Avalonia.iOS;
using Foundation;
using KTISV.Services;
using UIKit;

namespace KTISV.iOS
{
    [Register("AppDelegate")]
    public class AppDelegate : AvaloniaAppDelegate<App>
    {
        protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
        {
            // 要在 Avalonia 建 ViewModel 之前註冊引擎
            Platform.Capabilities = new IosCapabilities();
            Platform.HostFactory = () => new NativeEngineHost(new IosAudioBackend(), new IosMediaDecoder());
            return base.CustomizeAppBuilder(builder).WithInterFont();
        }
    }

    public static class Program
    {
        public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));
    }

    internal sealed class IosCapabilities : IPlatformCapabilities
    {
        public bool SupportsVirtualMicrophone => false;
        public bool SupportsHeavyMedia => false;
        public bool IsMobile => true;
        public string PlatformName => "iOS";
    }
}
