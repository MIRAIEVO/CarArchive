using CarArchive.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CarArchive;

public sealed partial class MainPage
{
    private IReadOnlyList<CategorySuggestion> categoryItems = [];
    private IReadOnlyDictionary<string,string[]> categoryFolders=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
    private CategorySearchIndex categorySearch=new([]);
    private string categorySignature = "";
    private string? suggestionsGroupId;
    private bool folderSuggestionsActive;
    private bool categoryClosed;
    private CancellationTokenSource? categoryCancellation;
    private int categoryVersion;
    private Task categoryRefresh = Task.CompletedTask;
    private int archiveCatalogRevision;
    private long lastCatalogScan;
    private void RefreshSuggestionsIfStale()
    {
        if(categorySignature!=CategorySignature() ||
            (categoryRefresh.IsCompleted && Environment.TickCount64-lastCatalogScan>60000))
            _=RefreshCategoryCatalogAsync(true);
    }

    private async Task ScheduleArchiveCatalogRefreshAsync()
    {
        var revision=++archiveCatalogRevision;
        await Task.Delay(300);
        if(categoryClosed || revision!=archiveCatalogRevision || VM.Groups.Any(group=>group.IsWorking && group.TaskKind is "归档" or "恢复归档" or "撤销"))return;
        await RefreshCategoryCatalogAsync(true);
    }

    private string CategorySignature() => VM.State.Settings.ArchiveRoot.Trim();

    private Task RefreshCategoryCatalogAsync(bool force = false)
    {
        if (categoryClosed) return Task.CompletedTask;
        var signature = CategorySignature();
        if (!force && signature == categorySignature) return categoryRefresh;
        var changed = signature != categorySignature;
        categorySignature = signature;
        categoryCancellation?.Cancel();
        categoryCancellation?.Dispose();
        categoryCancellation = new();
        var ct = categoryCancellation.Token;
        var version = ++categoryVersion;
        var root = VM.State.Settings.ArchiveRoot;
        var guide=VM.Naming.Guide;
        lastCatalogScan=Environment.TickCount64;
        if (changed)
        {
            categoryItems = [];
            categoryFolders=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
            categorySearch=new([]);brandItems=[];brandSearch=new([]);
            CloseFolderSuggestions();CloseBrandSuggestions();
            UpdateExistingCategories();
        }
        return categoryRefresh = LoadAsync();

        async Task LoadAsync()
        {
            try
            {
                if(string.IsNullOrWhiteSpace(root))return;
                var cache=Path.Combine(NamingGuideStore.DirectoryFor(ViewModels.MainViewModel.DataDirectory,root),"suggestions.json");
                if(categoryItems.Count==0 && brandItems.Count==0)
                {
                    var saved=await Task.Run(()=>CategoryCatalogService.ReadCache(cache,root),ct);
                    if(saved!=null)await PublishAsync(saved);
                }
                ct.ThrowIfCancellationRequested();
                var live=await Task.Run(()=>
                {
                    if(!Directory.Exists(root))return null;
                    var snapshot=CategoryCatalogService.Scan(root,ct);
                    if(snapshot.Warnings.Count==0 && Directory.Exists(root))
                    {
                        ct.ThrowIfCancellationRequested();
                        CategoryCatalogService.SaveCache(cache,root,snapshot);
                        return snapshot;
                    }
                    return null;
                },ct);
                if(live!=null)await PublishAsync(live);
                async Task PublishAsync(CategoryCatalogResult catalog)
                {
                    var (result,search,brands,brandIndex,folders) = await Task.Run(() =>
                    {

                        var brands=(catalog.BrandDirectories ?? []).Select(name=>new CategorySuggestion(name,name,Path.Combine(root,name),true)).ToArray();
                        var folders=catalog.Items.Where(item=>item.Exists).GroupBy(item=>item.BrandDirectory,StringComparer.OrdinalIgnoreCase)
                            .ToDictionary(group=>group.Key,group=>group.Select(item=>item.FolderName).OrderBy(name=>name,StringComparer.OrdinalIgnoreCase).ToArray(),StringComparer.OrdinalIgnoreCase);
                        return (catalog,new CategorySearchIndex(catalog.Items,guide),brands,new CategorySearchIndex(brands),folders);
                    }, ct);
                    if (categoryClosed || ct.IsCancellationRequested || version != categoryVersion) return;
                    categoryItems = result.Items;
                    categoryFolders=folders;
                    categorySearch=search;brandItems=brands;brandSearch=brandIndex;
                    UpdateExistingCategories();
                    if (folderSuggestionsActive && InputFocused(FolderEdit)) UpdateFolderSuggestions();
                    if(brandSuggestionsActive && InputFocused(TargetBrandEdit)) UpdateBrandSuggestions();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (categoryClosed || version != categoryVersion) return;
                categorySignature = "";
                VM.Status = "分类建议暂不可用，可继续手动填写：" + error.Message;
            }
        }
    }

    private int suggestionRequest;
    private void CloseFolderSuggestions()
    {
        ++suggestionRequest;
        folderSuggestionsActive = false;
        suggestionsGroupId = null;
        CloseSuggestionSurface(FolderEdit);
    }

    private async void UpdateFolderSuggestions()
    {
        if (displayed?.Editable != true || displayed != VM.Selected) { CloseFolderSuggestions(); return; }
        if (string.IsNullOrWhiteSpace(FolderEdit.Text)) { CloseFolderSuggestions(); return; }
        var request=++suggestionRequest;
        var owner=displayed;
        var index=categorySearch;
        var query=FolderEdit.Text;
        var brand=TargetBrandEdit.Text;
        try
        {
            if(!index.TryRecent(query,brand,out var matches))
            {
                if(categoryItems.Count>500)
                {
                    await Task.Delay(25);
                    if(request!=suggestionRequest || categoryClosed)return;
                    matches=await Task.Run(()=>index.Match(query,brand));
                }
                else matches=index.Match(query,brand);
            }
            if(categoryClosed || request!=suggestionRequest || owner!=displayed || owner!=VM.Selected ||
                !owner.Editable || index!=categorySearch || FolderEdit.Text!=query || TargetBrandEdit.Text!=brand)return;
            suggestionsGroupId=owner.Id;
            PresentSuggestions(FolderEdit,matches);
        }
        catch(Exception ex){CrashJournal.Fault("Catalog.Match",ex,owner.Id);}
    }
    private void OpenFolderSuggestions()
    {
        if(!initialized || rendering || displayed?.Editable!=true || displayed!=VM.Selected) return;
        CloseBrandSuggestions();folderSuggestionsActive=true;UpdateFolderSuggestions();RefreshSuggestionsIfStale();
    }

    private void Folder_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!initialized || rendering || displayed?.Editable != true || args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        // The inner TextBox may deliver its text event after a programmatic render has finished.
        // Model-equal text is not a user edit and must not mark another group as manually named.
        EnglishInput(sender);
        var name=NamingService.CleanGeneratedName(sender.Text);
        if (name == displayed.FolderName) return;
        var before=VM.CaptureEdits([displayed]);
        displayed.ManualName = true;
        displayed.FolderName = name;
        displayed.AppliedRule = "手动修改名称";VM.RecordEdits(before,new(){displayed.Id},true);
        CrashJournal.Trace("Archive.NameEdited",displayed.Id);VM.MarkTouched(displayed);
        displayed.Refresh();
        RuleText.Text = displayed.AppliedRule;
        var wasRendering = rendering;
        rendering = true;
        try { ExistingBox.SelectedItem = null; }
        finally { rendering = wasRendering; }
        UpdateTargetPath();
        folderSuggestionsActive = true;
        UpdateFolderSuggestions();
        editorSaveTimer.Stop();
        editorSaveTimer.Start();
    }

    private void Folder_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        CommitFolderText();
    }

    private void CommitFolderText()
    {
        CloseFolderSuggestions();
        if(rendering || displayed?.Editable!=true || displayed!=VM.Selected)return;
        editorSaveTimer.Stop();
        var value=NamingService.CleanGeneratedName(FolderEdit.Text);
        if(value!=displayed.FolderName)
        {
            var before=VM.CaptureEdits([displayed]);
            displayed.FolderName=value;
            displayed.ManualName=true;
            displayed.AppliedRule="手动修改名称";
            VM.MarkTouched(displayed);
            VM.RecordEdits(before,new(){displayed.Id},true);
            displayed.Refresh();
            UpdateTargetPath();
        }
        FlushEditor();
        VM.SaveGroup(displayed);
    }

    private void ChooseCategory(CategorySuggestion suggestion)
    {
        if (rendering || displayed?.Editable != true || displayed != VM.Selected || suggestionsGroupId != displayed.Id) return;
        if (categorySignature != CategorySignature() || !categoryItems.Contains(suggestion))
        { CloseFolderSuggestions(); _ = RefreshCategoryCatalogAsync(); return; }
        ApplyCategory(suggestion);
    }

    private void ApplyCategory(CategorySuggestion suggestion)
    {
        if (displayed?.Editable != true || displayed != VM.Selected) return;
        if(!suggestion.Exists || categorySignature!=CategorySignature() ||
            !categoryFolders.TryGetValue(suggestion.BrandDirectory,out var known) || !known.Contains(suggestion.FolderName))
        {
            CloseFolderSuggestions();VM.Status="该分类目录已不存在，请重新选择。";_=RefreshCategoryCatalogAsync(true);return;
        }
        editorSaveTimer.Stop();
        FlushEditor();
        var before=VM.CaptureEdits([displayed]);CategoryCatalogService.Apply(displayed, suggestion);VM.RecordEdits(before,new(){displayed.Id});
        VM.MarkTouched(displayed);
        CloseFolderSuggestions();
        rendering = true;
        try
        {
            FolderEdit.Text = displayed.FolderName;
            TargetBrandEdit.Text = displayed.TargetBrand;
            RuleText.Text = displayed.AppliedRule;
            UpdateExistingCategories();
            UpdateTargetPath();
        }
        finally { rendering = false; }
        VM.SaveGroup(displayed);
    }

    private void UpdateExistingCategories()
    {
        var wasRendering = rendering;
        rendering = true;
        try
        {
            var folders=categoryFolders.GetValueOrDefault(TargetBrandEdit.Text.Trim());
            if(!ReferenceEquals(ExistingBox.ItemsSource,folders))ExistingBox.ItemsSource=folders;
            ExistingBox.SelectedItem = null;
        }
        finally { rendering = wasRendering; }
    }

    private void UpdateTargetPath()
    {
        var root = VM.State.Settings.ArchiveRoot;
        var brand = TargetBrandEdit.Text.Trim();
        var name = FolderEdit.Text.Trim();
        OpenBrandButton.IsEnabled=BrandDirectoryPath() is not null;
        OpenModelButton.IsEnabled=ModelDirectoryPath() is not null;
        var text = "";
        try
        {
            if (root.Length > 0 && brand.Length > 0 && name.Length > 0)
                text = Path.GetFullPath(Path.Combine(root, NamingService.SafeSegment(brand), NamingService.SafeSegment(name)));
        }
        catch (ArgumentException) { text = "名称或品牌目录无效，请修改后归档"; }
        if(displayed is not null)
        {
            var recognized=displayed.ManualTargetBrand && displayed.Confirmed.Brand.Length>0?VM.Naming.ResolveBrand(displayed.Confirmed,VM.State):"";
            RuleText.Text=displayed.AppliedRule+(displayed.ManualTargetBrand && recognized.Length>0 && !recognized.Equals(brand,StringComparison.OrdinalIgnoreCase)?$" · 手动品牌目录：{brand}；识别品牌：{recognized}":"");
            ToolTipService.SetToolTip(RuleText,RuleText.Text);
        }
        TargetPathText.Text = text.Length>0 && Path.IsPathFullyQualified(text)
            ? Path.GetRelativePath(root,text).Replace(Path.DirectorySeparatorChar,'／') : text;
        ToolTipService.SetToolTip(TargetPathText, text);
    }
    private string? BrandDirectoryPath()
    {
        var root=VM.State.Settings.ArchiveRoot;
        if(!Path.IsPathFullyQualified(root))return null;
        try
        {
            var path=Path.Combine(root,NamingService.SafeSegment(TargetBrandEdit.Text));
            return path;
        }
        catch(ArgumentException){return null;}
    }
    private string? ModelDirectoryPath()
    {
        if (displayed is { Archived: true } group &&
            group.Photos.FirstOrDefault(photo => !photo.Excluded && Path.IsPathFullyQualified(photo.Path)) is { } archivedPhoto)
            return Path.GetDirectoryName(archivedPhoto.Path);

        var brand = BrandDirectoryPath();
        if (brand is null) return null;
        try { return Path.Combine(brand,NamingService.SafeSegment(FolderEdit.Text)); }
        catch (ArgumentException) { return null; }
    }
    private async void OpenBrand_Click(object sender,RoutedEventArgs e) =>
        await OpenArchiveFolderAsync(BrandDirectoryPath(),"品牌目录");

    private async void OpenModel_Click(object sender,RoutedEventArgs e) =>
        await OpenArchiveFolderAsync(ModelDirectoryPath(),"车型目录");

    private async Task OpenArchiveFolderAsync(string? directory,string label)
    {
        try
        {
            if (directory is null || !await Task.Run(() => Directory.Exists(directory)))
            {
                VM.Status=$"{label}不存在";
                return;
            }
            if (!await Windows.System.Launcher.LaunchFolderPathAsync(directory)) VM.Status=$"无法打开{label}";
        }
        catch (Exception error) { VM.Status=error.Message; }
    }
}
