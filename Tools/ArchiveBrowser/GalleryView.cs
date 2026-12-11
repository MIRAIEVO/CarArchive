using System.Diagnostics;
using CarArchive.Core;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Pickers;

namespace ArchiveBrowser;

public sealed class GalleryView : Grid,IDisposable
{
    public static string Install=>Path.GetDirectoryName(typeof(GalleryView).Assembly.Location)!;
    public static string DefaultData=>Environment.GetEnvironmentVariable("CARARCHIVE_BROWSER_DATA_DIR")??Path.Combine(Directory.GetParent(Install)!.FullName,"Data");
    const string Origin="https://gallery.cararchive.invalid/";
    readonly WebView2 web=new();
    readonly SolidColorBrush shellBackground=new();
    readonly CancellationTokenSource lifetime=new();
    readonly SemaphoreSlim writes=new(1);
    readonly string data=DefaultData;
    record Preferences(string Root="",int CacheMiB=4096,string Pair="");
    Preferences prefs=new();
    Catalog? catalog;FileJobs jobs=null!;ThumbnailCache cache=null!;
    BrandCatalogCache modelCatalogCache=null!;
    string viewSettingsPath="";
    GalleryViewPreferences? viewPreferences;
    readonly SemaphoreSlim viewWrites=new(1);
    Func<string,string,IReadOnlyList<BrandModelRow>>? archivedRows;
    CancellationTokenSource? indexing,modelSearch;Task scan=Task.CompletedTask;
    nint hwnd;string paired="",root="";bool disposed;
    string Settings=>Path.Combine(data,"preferences.json");
    public GalleryView()
    {
        Background=shellBackground;
        Children.Add(web);
        ApplyShellTheme();
        ActualThemeChanged+=(_,_)=>{if(!disposed)ApplyShellTheme();};
    }
    void ApplyShellTheme()
    {
        var dark=ActualTheme==ElementTheme.Dark;
        var color=new AccessibilitySettings().HighContrast
            ? new UISettings().GetColorValue(UIColorType.Background)
            : dark?Windows.UI.Color.FromArgb(255,38,36,45):Windows.UI.Color.FromArgb(255,247,241,246);
        // WinUI's WebView2 composites transparent pixels against its own background.
        // Use the same native brush on the title bar and the web surface.
        shellBackground.Color=color;
        web.DefaultBackgroundColor=color;
        if(web.CoreWebView2 is {} core)
            core.Profile.PreferredColorScheme=dark?CoreWebView2PreferredColorScheme.Dark:CoreWebView2PreferredColorScheme.Light;
    }
    public void Initialize(string initialRoot,nint handle,string classifierProgram) =>
        InitializeCatalog(initialRoot,handle,classifierProgram,null,null);

    public async void InitializeCatalog(string initialRoot,nint handle,string classifierProgram,
        Func<string,string,IReadOnlyList<BrandModelRow>>? history,string? modelCacheDirectory)
    {
        try{
            hwnd=handle;Directory.CreateDirectory(data);
            archivedRows=history;modelCatalogCache=new(modelCacheDirectory??data);
            viewSettingsPath=Path.Combine(modelCacheDirectory??data,"view.json");
            viewPreferences=await Task.Run(()=>GalleryViewPreferences.Load(viewSettingsPath));
            if(File.Exists(Settings))prefs=JsonSerializer.Deserialize<Preferences>(await File.ReadAllTextAsync(Settings))??new();
            paired=classifierProgram.Length>0?classifierProgram:prefs.Pair;
            if(paired.Length==0){var bundled=Path.GetFullPath(Path.Combine(Install,"../../../Program"));if(File.Exists(Path.Combine(bundled,"CarArchive.exe")))paired=bundled;}
            var first=Directory.Exists(initialRoot)?initialRoot:prefs.Root;
            jobs=new(data);cache=new(data);await Task.Run(()=>cache.ApplyLimit(prefs.CacheMiB));
            if(Directory.Exists(first))await SetRoot(first);
            await web.EnsureCoreWebView2Async();
            var core=web.CoreWebView2;
            ApplyShellTheme();
            core.SetVirtualHostNameToFolderMapping("gallery.cararchive.invalid",Path.Combine(Install,"Web"),CoreWebView2HostResourceAccessKind.Deny);
            core.Settings.AreHostObjectsAllowed=false;core.Settings.AreDefaultContextMenusEnabled=false;core.Settings.AreDevToolsEnabled=false;
            core.NavigationStarting+=(_,e)=>{if(e.Uri!=Origin+"index.html")e.Cancel=true;};
            core.NewWindowRequested+=(_,e)=>e.Handled=true;
            core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            core.WebMessageReceived+=Message;core.Navigate(Origin+"index.html");
        }catch(Exception e){if(disposed)return;Children.Clear();Children.Add(new TextBlock{Text="图库无法启动 · "+e.Message,Margin=new Thickness(30),TextWrapping=TextWrapping.Wrap});}
    }
    async Task SetRoot(string path){
        path=LibraryPaths.Canonical(path);LibraryPaths.NoLink(path);
        await StopScan();var next=await Task.Run(()=>new Catalog(path,data));root=path;catalog=next;prefs=prefs with{Root=path};Save();StartScan();
    }
    void Save()=>LibraryPaths.WriteJson(Settings,prefs);
    void StartScan(){if(disposed||catalog==null)return;indexing=new();var c=catalog;var token=indexing.Token;scan=Task.Run(()=>c.ScanAsync(token));}
    async Task StopScan(){indexing?.Cancel();await scan;indexing?.Dispose();indexing=null;}
    public async void Refresh(){if(disposed||catalog==null||!writes.Wait(0))return;try{await StopScan();StartScan();}catch(Exception ex){if(catalog!=null)catalog.Status=ex.Message;}finally{writes.Release();}}
    async Task<string?> Pick(){
        var picker=new FolderPicker();picker.FileTypeFilter.Add("*");WinRT.Interop.InitializeWithWindow.Initialize(picker,hwnd);return (await picker.PickSingleFolderAsync())?.Path;
    }
    async void Message(CoreWebView2 sender,CoreWebView2WebMessageReceivedEventArgs e){
        if(disposed||e.Source!=Origin+"index.html")return;int id=0;
        try{
            using var doc=JsonDocument.Parse(e.WebMessageAsJson);var a=doc.RootElement;
            if(a.GetProperty("v").GetInt32()!=1)return;id=a.GetProperty("id").GetInt32();
            var result=await Handle(a.GetProperty("cmd").GetString()!,a.GetProperty("args"));Reply(new{id,result});
        }catch(Exception error){Reply(new{id,error=error.GetBaseException().Message});}
    }
    void Reply(object msg){if(!disposed)web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(msg));}
    static string S(JsonElement a,string n)=>a.TryGetProperty(n,out var p)?p.GetString()??"":"";
    static string[] Paths(JsonElement a)=>a.TryGetProperty("paths",out var p)?p.Deserialize<string[]>()??[]:[];
    async Task<object?> Handle(string cmd,JsonElement a){
        var ct=lifetime.Token;
        if(cmd=="state")return new{root,paired,limit=prefs.CacheMiB,status=catalog?.Status??"请选择归档根目录",revision=catalog?.Revision??0,view=viewPreferences};
        if(cmd=="saveView"){
            var value=(a.Deserialize<GalleryViewPreferences>(StateStore.Json)??new()).Normalize();
            await viewWrites.WaitAsync(ct);
            try
            {
                await Task.Run(()=>LibraryPaths.WriteJson(viewSettingsPath,value),ct);
                viewPreferences=value;
            }
            finally {viewWrites.Release();}
            return value;
        }
        if(cmd=="pair"){
            var dir=await Pick();if(dir==null)return null;
            var program=Directory.Exists(Path.Combine(dir,"Program"))?Path.Combine(dir,"Program"):dir;
            if(!File.Exists(Path.Combine(program,"CarArchive.exe")))throw new IOException("请选择含有 CarArchive 2.0 的位置。");
            paired=program;prefs=prefs with{Pair=program};Save();return paired;
        }
        if(cmd=="limit"){await Task.Run(()=>cache.ApplyLimit(a.GetProperty("value").GetInt32()));prefs=prefs with{CacheMiB=cache.LimitMiB};Save();return cache.LimitMiB;}
        if(cmd=="root"||cmd=="refresh"){
            var choice=cmd=="root"?await Pick():root;if(string.IsNullOrEmpty(choice))return null;
            await writes.WaitAsync(ct);try{await SetRoot(choice);}finally{writes.Release();}return root;
        }
        var c=catalog??throw new IOException("请先选择归档根目录。");var library=root;
        switch(cmd){
            case "folders":return await Task.Run(c.Folders,ct);
            case "covers":return await Task.Run(()=>c.Covers(S(a,"brand")),ct);
            case "modelSearch":return await SearchModelsAsync(c,library,S(a,"brand"),S(a,"model"),S(a,"withinBrand"),ct);
            case "brandCatalog":
                var requestedBrand=S(a,"brand");
                var previous=archivedRows?.Invoke(library,requestedBrand)??[];
                return await LoadBrandCatalogAsync(library,requestedBrand,previous,ct);
            case "brandCatalogRevision":
                return await Task.Run(()=>BrandWorkbook.Revision(
                    BrandWorkbook.SourcePath(LibraryPaths.Resolve(library,S(a,"brand"),1,1))),ct);
            case "editBrandCatalog":
                using (await RootWriter.EnterAsync(library,ct))
                {
                    if (library!=root) throw new IOException("图库已切换，请重新选择。");
                    return await Task.Run(()=>EditBrandCatalog(library,a),ct);
                }
            case "query":return await Task.Run(()=>c.Query(a),ct);
            case "thumb":return await Task.Run(()=>cache.Read(Media(library,S(a,"path")),a.TryGetProperty("large",out var big)&&big.GetBoolean(),ct),ct);
            case "openFolder":
            {
                var brand=S(a,"brand");
                var model=S(a,"model");
                var directory=library;
                if (model.Length>0)
                    directory=LibraryPaths.Resolve(library,Path.Combine(LibraryPaths.Child("",brand),LibraryPaths.Child("",model)),2,2);
                else if (brand.Length>0)
                    directory=LibraryPaths.Resolve(library,LibraryPaths.Child("",brand),1,1);
                LibraryPaths.NoLink(directory);
                if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("当前目录已移走或无法访问，请刷新图库。");
                using var launched=Process.Start(new ProcessStartInfo(directory){UseShellExecute=true});
                return null;
            }
            case "open":Process.Start(new ProcessStartInfo(Media(library,S(a,"path"))){UseShellExecute=true});return null;
            case "pending":return await Task.Run(()=>jobs.Pending(library).Select(j=>new{id=j.Id,action=j.Action,count=j.Items.Count,done=j.Items.Count(x=>x.Phase=="done")}).ToArray());
        }
        await writes.WaitAsync(ct);
        try{
            if(library!=root)throw new IOException("图库已切换，请重新选择。");
            using var lease=await RootWriter.EnterAsync(library,ct);
            await StopScan();
            return await Task.Run(async ()=>{
                var paths=Paths(a);
                if(cmd=="label"){c.Label(paths,S(a,"label"));return (object?)null;}
                if(cmd=="rename"){
                    var src=LibraryPaths.Resolve(library,S(a,"path"),1,2);var dest=LibraryPaths.Child(Path.GetDirectoryName(src)!,S(a,"name"));
                    if(!Directory.Exists(src)||Directory.Exists(dest)||File.Exists(dest))throw new IOException("原目录不存在或新名称已被使用。");
                    var before=Directory.EnumerateFiles(src,"*",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint}).Where(LibraryPaths.Media).ToArray();
                    var owner=Path.GetDirectoryName(src)!;
                    var modelDirectory=!owner.Equals(library,StringComparison.OrdinalIgnoreCase);
                    if (modelDirectory) BrandWorkbook.CheckRename(owner,Path.GetFileName(src),Path.GetFileName(dest));
                    Directory.Move(src,dest);
                    try
                    {
                        if (modelDirectory) BrandWorkbook.Rename(owner,Path.GetFileName(src),Path.GetFileName(dest));
                    }
                    catch
                    {
                        Directory.Move(dest,src);
                        throw;
                    }
                    foreach(var path in before)c.Relocate(path,Path.Combine(dest,Path.GetRelativePath(src,path)),false);
                    return null;
                }
                Job job;
                if(cmd is "resume" or "rollback"){job=jobs.Pending(library).Single(j=>j.Id==S(a,"id"));}
                else if(cmd=="transfer"||cmd=="move"||cmd=="copy"||cmd=="merge"||cmd=="recycle"){
                    string destination="",merge="";
                    if(cmd=="transfer"){
                        if(paths.Length==0||paths.Select(p=>Path.GetDirectoryName(Media(library,p))).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=1)throw new IOException("再分类只能选择同一车型目录内的文件。");
                        if(paths.Any(p=>Path.GetExtension(p).ToLowerInvariant() is ".webm" or ".mts" or ".m2ts" or ".3gp"))throw new IOException("所选视频格式暂不支持再分类。");
                        var inbox=await Pairing.Request(paired,"ready",library,"",[],true,ct);destination=Path.Combine(inbox,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(destination);
                    }else if(cmd!="recycle"){
                        destination=LibraryPaths.Resolve(library,S(a,"dest"),2,2);if(!Directory.Exists(destination))throw new DirectoryNotFoundException(destination);
                    }
                    if(cmd=="merge"){
                        merge=LibraryPaths.Resolve(library,S(a,"source"),2,2);
                        if(Directory.EnumerateDirectories(merge).Any())throw new IOException("源车型含有子目录，请先单独整理。");
                        paths=Directory.GetFiles(merge);
                    }
                    job=jobs.Plan(library,cmd,paths,destination,merge);
                }else throw new IOException("不支持的操作。");
                string stage="";
                if(job.Action=="transfer"){
                    var inbox=await Pairing.Request(paired,"ready",library,"",[],false,ct);
                    stage=LibraryPaths.Resolve(inbox,Path.GetDirectoryName(job.Items[0].Destination)!,1,1);
                    if(!Guid.TryParseExact(Path.GetFileName(stage),"N",out _))throw new IOException("暂存位置无效。");
                }
                if(cmd=="rollback"){
                    if(job.Action!="transfer")throw new IOException("此操作不能还原。");
                    if(await Pairing.Request(paired,"accepted",library,Path.GetFileName(stage),[],false,ct)=="yes")throw new IOException("分类器已经接收此组，请从分类器操作。");
                    jobs.RollbackTransfer(job,stage,ct);return job.Items.Count;
                }
                // The classifier may have accepted and already archived the group before a lost acknowledgement.
                if(job.Action=="transfer"&&await Pairing.Request(paired,"accepted",library,Path.GetFileName(stage),[],false,ct)=="yes"){jobs.Finish(job);return job.Items.Count;}
                await jobs.Execute(job,stage,c,ct);
                if(job.Action=="transfer"){
                    await Pairing.Request(paired,"import",library,Path.GetFileName(stage),job.Items.Select(x=>Path.GetFileName(x.Destination)).ToArray(),false,ct);
                    jobs.Finish(job);
                }
                return job.Items.Count;
            },ct);
        }finally{if(!disposed&&indexing==null)StartScan();writes.Release();}
    }
    private async Task<object> SearchModelsAsync(Catalog catalog,string library,string brandText,string modelText,string withinBrand,CancellationToken ct)
    {
        modelSearch?.Cancel();
        using var request=CancellationTokenSource.CreateLinkedTokenSource(ct);
        modelSearch=request;
        try
        {
            return await Task.Run(()=>
            {
                var token=request.Token;
                var brandWords=Words(brandText);
                var modelWords=Words(modelText);
                var folders=catalog.Folders();
                var scope=withinBrand.Length>0?withinBrand:
                    folders.Keys.FirstOrDefault(name=>name.Equals(brandText,StringComparison.OrdinalIgnoreCase))??"";
                var brands=folders
                    .Where(item=>scope.Length>0?item.Key.Equals(scope,StringComparison.OrdinalIgnoreCase):Matches(item.Key,brandWords))
                    .Select(item=>(Brand:item.Key,Models:item.Value.Where(model=>Matches(model,modelWords)).ToArray()))
                    .Where(item=>item.Models.Length>0).ToArray();
                var batches=new object[brands.Length][];
                var unreadable=0;
                Parallel.For(0,brands.Length,new ParallelOptions {MaxDegreeOfParallelism=4,CancellationToken=token},i=>
                {
                    var (brand,names)=brands[i];
                    var directory=LibraryPaths.Resolve(library,brand,1,1);
                    var known=new Dictionary<string,BrandModelRow>(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        foreach (var row in BrandWorkbook.Read(BrandWorkbook.SourcePath(directory)).Rows)
                            known.TryAdd(row.Folder,row);
                    }
                    catch (Exception error)
                    {
                        Interlocked.Increment(ref unreadable);
                        CrashJournal.Fault("Gallery.CatalogSearch",error);
                    }
                    if (names.Any(name=>!known.ContainsKey(name)))
                        foreach (var row in BrandWorkbook.GuideRows(brand)) known.TryAdd(row.Folder,row);
                    var covers=catalog.Covers(brand);
                    batches[i]=names.Select(name=>(object)new {brand,name,
                        row=known.GetValueOrDefault(name)??BrandWorkbook.FromFolder(brand,name),cover=covers.GetValueOrDefault(name)}).ToArray();
                });
                return new {models=batches.SelectMany(batch=>batch).ToArray(),unreadable};
            },request.Token);
        }
        finally {if (ReferenceEquals(modelSearch,request)) modelSearch=null;}

        static string[] Words(string text)=>text.Trim().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        static bool Matches(string text,string[] words)=>words.All(word=>text.Contains(word,StringComparison.OrdinalIgnoreCase));
    }

    private async Task<object> LoadBrandCatalogAsync(string library,string brand,IReadOnlyList<BrandModelRow> previous,CancellationToken ct)
    {
        var directory=LibraryPaths.Resolve(library,brand,1,1);
        var path=BrandWorkbook.SourcePath(directory);
        var snapshot=new BrandCatalogSnapshot("",[]);
        try
        {
            using var lease=await RootWriter.EnterAsync(library,ct);
            var current=catalog;
            var (sync,refreshIndex)=await Task.Run(()=>
            {
                snapshot=BrandWorkbook.Read(path,modelCatalogCache);
                var result=BrandWorkbook.Synchronize(directory,Candidates,modelCatalogCache,ct);
                return (result,result.FoldersChanged && current?.MatchesModelFolders(brand,result.Folders)==false);
            },ct);
            if (refreshIndex && library==root) Refresh();
            return new {revision=sync.Snapshot.Revision,rows=sync.Snapshot.Rows,folders=sync.Folders,warning=""};
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new {revision=snapshot.Revision,rows=snapshot.Rows,folders=(string[]?)null,
                warning="车型资料未同步："+error.Message};
        }

        IEnumerable<BrandModelRow> Candidates()
        {
            return previous.Concat(BrandWorkbook.GuideRows(brand)).GroupBy(row=>row.Folder,StringComparer.OrdinalIgnoreCase)
                .Select(group=>
                {
                    var data=group.ToArray();
                    string Known(Func<BrandModelRow,string> field)=>data.Select(field).FirstOrDefault(value=>!string.IsNullOrWhiteSpace(value))??"";
                    return new BrandModelRow(group.Key,Known(row=>row.Series),Known(row=>row.Code),
                        Known(row=>row.Phase),Known(row=>row.Years),Known(row=>row.WorldwideLimit));
                });
        }
    }

    private static object EditBrandCatalog(string library,JsonElement args)
    {
        var brand=S(args,"brand");
        var folder=S(args,"folder");
        var model=LibraryPaths.Resolve(library,Path.Combine(LibraryPaths.Child("",brand),LibraryPaths.Child("",folder)),2,2);
        if (!Directory.Exists(model)) throw new DirectoryNotFoundException("车型目录已移走或不存在，请刷新。");
        var catalog=BrandWorkbook.Edit(Path.GetDirectoryName(model)!,Path.GetFileName(model),S(args,"column"),S(args,"previous"),S(args,"value"));
        return new {revision=catalog.Revision,rows=catalog.Rows};
    }

    static string Media(string library,string path){var p=LibraryPaths.Resolve(library,path,3,3);if(!LibraryPaths.Media(p))throw new IOException("不支持的媒体类型。");return p;}
    public void Dispose(){disposed=true;lifetime.Cancel();indexing?.Cancel();web.Close();}
}