using System.IO.Pipes;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using ArchiveBrowser;
using CarArchive.Core;
using CarArchive.Services;
using CarArchive.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CarArchive;

public sealed partial class MainWindow
{
    readonly CancellationTokenSource galleryLifetime=new();
    FrameworkElement? gallery;
    MainPage Classifier=>(MainPage)RootFrame.Content;
    void StartGalleryReceiver()
    {
        var stop=galleryLifetime.Token;
        _=Task.Run(()=>ReceiveTransfers(stop));
        Closed+=(_,_)=>{galleryLifetime.Cancel();(gallery as IDisposable)?.Dispose();};
    }
    async void ToggleGallery(object sender,RoutedEventArgs e)
    {
        try{
            if(GalleryHost.Visibility==Visibility.Visible){ShowClassifier();return;}
            if(gallery==null){
                var path=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,@"..\Tools\ArchiveBrowser\Program\ArchiveBrowser.dll"));
                if(!File.Exists(path))throw new FileNotFoundException("找不到独立图库组件，请完整解压 2.0 便携包。",path);
                var assembly=AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
                var type=assembly.GetType("ArchiveBrowser.GalleryView",true)!;
                gallery=(FrameworkElement)Activator.CreateInstance(type)!;GalleryHost.Children.Add(gallery);
                var root=Classifier.VM.State.Settings.ArchiveRoot;
                var handle=WinRT.Interop.WindowNative.GetWindowHandle(this);
                if (type.GetMethod("InitializeCatalog") is {} initializeCatalog)
                    initializeCatalog.Invoke(gallery,[root,handle,AppContext.BaseDirectory,
                        new Func<string,string,IReadOnlyList<BrandModelRow>>(Classifier.VM.ArchivedBrandRows),
                        Path.Combine(MainViewModel.DataDirectory,"gallery")]);
                else type.GetMethod("Initialize")!.Invoke(gallery,[root,handle,AppContext.BaseDirectory]);
            }else gallery.GetType().GetMethod("Refresh")!.Invoke(gallery,null);
            AppTitleBar.Background=((Panel)gallery).Background;
            RootFrame.Visibility=Visibility.Collapsed;GalleryHost.Visibility=Visibility.Visible;UpdateWorkspaceButton(true);
        }catch(Exception ex){
            (gallery as IDisposable)?.Dispose();gallery=null;GalleryHost.Children.Clear();ShowClassifier();
            await new ContentDialog{XamlRoot=RootFrame.XamlRoot,Title="图库无法打开",Content=ex.GetBaseException().Message,CloseButtonText="确定"}.ShowAsync();
        }
    }
    void ShowClassifier(){
        AppTitleBar.ClearValue(Control.BackgroundProperty);
        GalleryHost.Visibility=Visibility.Collapsed;RootFrame.Visibility=Visibility.Visible;UpdateWorkspaceButton(false);Classifier.BrowserReturned();
    }
    void WorkspaceShell_SizeChanged(object sender,SizeChangedEventArgs e)
    {
        if(WorkspaceIcon is not null)WorkspaceIcon.Visibility=e.NewSize.Width<560?Visibility.Collapsed:Visibility.Visible;
    }
    void UpdateWorkspaceButton(bool browsing)
    {
        WorkspaceLabel.Text=browsing?"浏览模式":"分类模式";
        WorkspaceIcon.Glyph=browsing?"\uE8A9":"\uE8B7";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ModeButton,WorkspaceLabel.Text);
        ToolTipService.SetToolTip(ModeButton,browsing?"切换到分类模式":"切换到浏览模式");
    }
    async Task ReceiveTransfers(CancellationToken ct){
        string pipeName="CarArchive2-"+LibraryPaths.Key(LibraryPaths.Canonical(AppContext.BaseDirectory))[..32];
        while(!ct.IsCancellationRequested){
            try{
                using var pipe=new NamedPipeServerStream(pipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct);using var input=new StreamReader(pipe,Encoding.UTF8,leaveOpen:true);
                using var output=new StreamWriter(pipe,new UTF8Encoding(false),leaveOpen:true){AutoFlush=true};
                object response;
                try{var line=await input.ReadLineAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10),ct);
                    using var doc=JsonDocument.Parse(line??"");var request=doc.RootElement.Clone();
                    var done=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    if(!DispatcherQueue.TryEnqueue(async()=>{try{done.TrySetResult(await AcceptTransfer(request));}catch(Exception error){done.TrySetException(error);}}))throw new IOException("分类程序正在关闭。");
                    response=new{value=await done.Task.WaitAsync(ct)};
                }catch(Exception e){response=new{error=e.GetBaseException().Message};}
                await output.WriteLineAsync(JsonSerializer.Serialize(response));
            }catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}
            catch(IOException){await Task.Delay(100,ct);}
        }
    }
    async Task<string> AcceptTransfer(JsonElement a)
    {
        if(a.GetProperty("version").GetInt32()!=1)throw new IOException("不支持的图库交接版本。");
        var vm=Classifier.VM;
        string root=a.GetProperty("root").GetString()!;
        if(Directory.Exists(root)&&string.IsNullOrWhiteSpace(vm.State.Settings.ArchiveRoot)&&a.GetProperty("command").GetString()=="ready"){
            var choice=await new ContentDialog{XamlRoot=RootFrame.XamlRoot,Title="使用此图库作为归档根目录？",Content=root,PrimaryButtonText="使用此目录",CloseButtonText="取消"}.ShowAsync();
            if(choice==ContentDialogResult.Primary){vm.State.Settings.ArchiveRoot=root;vm.Save();await vm.FlushWritesAsync();}
        }
        if(!Directory.Exists(root)||string.IsNullOrWhiteSpace(vm.State.Settings.ArchiveRoot)||!LibraryPaths.Same(root,vm.State.Settings.ArchiveRoot))throw new IOException("请先将分类程序的归档根目录设为当前图库。");
        var inbox=Path.Combine(MainViewModel.DataDirectory,"Reclassification");
        var command=a.GetProperty("command").GetString();if(command=="ready"){Directory.CreateDirectory(inbox);return inbox;}
        if(vm.Busy)throw new IOException("分类程序正在导入文件，请稍后重试。");
        string id=Guid.ParseExact(a.GetProperty("id").GetString()!,"N").ToString("N");
        var folder=LibraryPaths.Resolve(inbox,id,1,1);
        string receipt=Path.Combine(folder,".accepted");
        var group=vm.Groups.FirstOrDefault(g=>g.Id==id);
        if(command=="accepted")return (group!=null||File.Exists(receipt))?"yes":"no";
        if(command!="import")throw new IOException("不支持的图库命令。");
        if(group==null&&!File.Exists(receipt)){
            var names=a.GetProperty("names").Deserialize<string[]>()??[];
            if(names.Length==0)throw new IOException("再分类组没有文件。");
            var paths=names.Select(name=>LibraryPaths.Resolve(folder,LibraryPaths.Child(folder,name),1,1)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(paths.Any(p=>!File.Exists(p)||!PhotoService.Extensions.Contains(Path.GetExtension(p))))throw new IOException("暂存文件缺失或格式不受支持。");
            await vm.ImportAsync(paths,true,default,id);group=vm.Groups.Single(g=>g.Id==id);
        }
        await vm.FlushWritesAsync();Directory.CreateDirectory(folder);await File.WriteAllTextAsync(receipt,id);
        if(group!=null){vm.Selected=group;ShowClassifier();Activate();}
        return id;
    }
}
public sealed partial class MainPage
{
    internal void BrowserReturned(){RenderSelection();_=RefreshCategoryCatalogAsync(true);}
}