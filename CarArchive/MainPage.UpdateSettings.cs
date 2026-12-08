using System.Runtime.InteropServices;
using CarArchive.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CarArchive;

public sealed partial class MainPage
{
    private static readonly HttpClient releaseClient=new(){Timeout=TimeSpan.FromSeconds(35)};

    private async Task CheckStartupUpdateAsync()
    {
#if DEBUG
        if(Environment.GetCommandLineArgs().Any(arg=>arg.StartsWith("--verify",StringComparison.Ordinal)))return;
#endif
        Version? latest;
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var installed=typeof(MainPage).Assembly.GetName().Version!;
            latest=await new ReleaseUpdateService(releaseClient).CheckLatestVersionAsync(installed,timeout.Token);
        }
        catch(Exception error) when(error is HttpRequestException or OperationCanceledException or
            InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return;
        }
        if(latest is null)return;
        while(!categoryClosed && ModalOpen())await Task.Delay(250);
        if(categoryClosed || XamlRoot is null)return;
        try
        {
            var result=await DialogAsync("发现新版本",Paragraph($"CarArchive {latest} 已发布。"),"前往更新",null,"稍后");
            if(result==ContentDialogResult.Primary)
                await Windows.System.Launcher.LaunchUriAsync(ReleaseUpdateService.LatestReleasePage);
        }
        catch(Exception error){CrashJournal.Fault("Update.StartupPrompt",error);}
    }

    private FrameworkElement BuildUpdateSettings(CancellationToken settingsToken)
    {
        var version=typeof(MainPage).Assembly.GetName().Version!;
        var displayedVersion=version.Build>0?version.ToString(3):version.ToString(2);
        var service=new ReleaseUpdateService(releaseClient);
        var check=new Button{Content="检查更新"};
        var status=Paragraph($"当前版本 {displayedVersion}");
        var progress=new ProgressBar{Maximum=100,Visibility=Visibility.Collapsed};
        var open=new Button{Content="打开下载位置",Visibility=Visibility.Collapsed};
        var panel=new StackPanel{Spacing=6,Margin=new Thickness(0,0,0,12)};
        panel.Children.Add(status);panel.Children.Add(check);panel.Children.Add(progress);panel.Children.Add(open);
        check.Click+=async (_,_)=>
        {
            check.IsEnabled=false;
            status.Text="正在检查正式版更新…";
            ReleaseUpdate? update;
            try
            {
                update=await service.CheckAsync(version,settingsToken);
                if(settingsToken.IsCancellationRequested)return;
                status.Text=update is null?$"当前版本 {displayedVersion} · 无可用更新":$"发现正式版 {update.Version}";
            }
            catch(Exception error)
            {
                if(!settingsToken.IsCancellationRequested)status.Text="检查更新失败："+error.Message;
                return;
            }
            finally{check.IsEnabled=true;}
            if(update is null || !check.IsLoaded)return;
            var download=new Button{Content="下载便携包"};
            var contents=new StackPanel{Spacing=8};
            contents.Children.Add(Paragraph($"发现新版 {update.Version}，大小 {update.Size/(1024.0*1024):F0} MB。"));
            contents.Children.Add(download);
            var prompt=new Flyout{Content=contents};
            download.Click+=async (_,_)=>
            {
                prompt.Hide();
                check.IsEnabled=false;
                open.Visibility=Visibility.Collapsed;
                progress.Value=0;progress.Visibility=Visibility.Visible;
                status.Text=$"正在下载 {update.Version}…";
                try
                {
                    var folder=DownloadsDirectory();
                    var meter=new Progress<double>(value=>progress.Value=value);
                    var path=await service.DownloadAsync(update,folder,meter,settingsToken);
                    status.Text="下载完成："+path;
                    open.Visibility=Visibility.Visible;
                }
                catch(Exception error)
                {
                    if(!settingsToken.IsCancellationRequested)status.Text="下载失败："+error.Message;
                }
                finally{progress.Visibility=Visibility.Collapsed;check.IsEnabled=true;}
            };
            prompt.ShowAt(check);
        };
        open.Click+=async (_,_)=> { try {await Windows.System.Launcher.LaunchFolderPathAsync(DownloadsDirectory());}
            catch(Exception error){status.Text=error.Message;} };
        return panel;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid folder,uint flags,nint token,out nint path);

    private static string DownloadsDirectory()
    {
        var id=new Guid("374DE290-123F-4565-9164-39C4925E467B");
        Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(id,0,0,out var path));
        try{return Marshal.PtrToStringUni(path)??throw new IOException("找不到 Windows 下载文件夹。");}
        finally{Marshal.FreeCoTaskMem(path);}
    }
}
