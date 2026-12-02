using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
namespace ArchiveBrowser;

public partial class App : Application
{
    private Window? window;
    public App() => InitializeComponent();
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new Window { Title = "车影图库 · Archive Browser" };
        var data = GalleryView.DefaultData;
        Directory.CreateDirectory(data);
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(data,"WebView"));
        window.SystemBackdrop=new Microsoft.UI.Xaml.Media.MicaBackdrop();
        var gallery = new GalleryView();
        window.Content=gallery;
        window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"Browser.ico"));
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1320,840));
        window.Closed += (_,_) => gallery.Dispose();
        window.Activate();
        void ApplyCaption()
        {
            if(!Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported() ||
                gallery.Background is not SolidColorBrush brush)
                return;
            var title=window.AppWindow.TitleBar;
            title.BackgroundColor=title.InactiveBackgroundColor=brush.Color;
            title.ButtonBackgroundColor=title.ButtonInactiveBackgroundColor=brush.Color;
        }
        ApplyCaption();
        gallery.ActualThemeChanged+=(_,_)=>ApplyCaption();
        gallery.Initialize("", WinRT.Interop.WindowNative.GetWindowHandle(window), "");
    }
}