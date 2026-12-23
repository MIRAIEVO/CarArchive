using System.Text.Json;
using CarArchive.Core;
using CarArchive.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace CarArchive;

public sealed partial class MainPage
{
    private PhotoGroup? displayed;
    private Photo? currentPhoto;
    private bool rendering;
    private bool initialized;
    private bool drawing;
    private Point cropStart;
    private int previewVersion;
    private bool widgetReady;
    private bool narrowLayout;
    private readonly DispatcherTimer editorSaveTimer=new() { Interval=TimeSpan.FromMilliseconds(250) };
    private CancellationTokenSource? previewCancellation;
    private nint WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow!);

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (initialized) return; initialized = true;
        ApplyAppearance();StartCrashHeartbeat();
        CrashJournal.Trace("Page.Loaded");
        App.MainWindow!.FitToDisplay(XamlRoot.RasterizationScale);
        InteractionSettings.Normalize(VM.State.Settings);
        UpdateModePresentation();
        WireSuggestions(FolderEdit,OpenFolderSuggestions,CloseFolderSuggestions);
        WireSuggestions(TargetBrandEdit,OpenBrandSuggestions,CloseBrandSuggestions);
        editorSaveTimer.Tick+=(_,_)=> { editorSaveTimer.Stop();if(displayed is not null && displayed.Editable) VM.SaveGroup(displayed); };
        VM.GroupUpdated+=OnGroupUpdated;
        VM.StructureUpdated+=()=> { if(displayed!=VM.Selected) { FlushEditor();RenderSelection(); } };
        VM.PhotoUpdated+=photo=> { if(currentPhoto?.AssetId==photo.AssetId && MainImage.Source is null) ObservePreviewAsync(currentPhoto).Forget(VM); };
        PreviewKeyDown+=Commands_KeyDown;
        RefreshCommandHints();InitializeContextMenus();InitializeMergeTracking();InitializeThumbnailSelectionTracking();InitializeActionPalette();
        _=PrepareIndependentPhotosAsync();_ = WarmClipboardAsync();_ = VM.RetryBrandCatalogWritesAsync();
        VM.Groups.CollectionChanged+=(_,_)=>ScheduleLookahead();
        App.MainWindow!.Closed += (_, _) => { categoryClosed=true;lookaheadCancellation.Cancel();warmQueue.Clear();packedFrames.Clear();readyPreviews.Clear();categoryCancellation?.Cancel();previewCancellation?.Cancel();FlushEditor();VM.Close();CrashJournal.Current?.Complete(); };
        RenderSelection();
        _ = InitializeNamingGuideAsync();
        _ = CheckStartupUpdateAsync();
        VM.PropertyChanged+=(_,args)=> { if(args.PropertyName==nameof(VM.Selected)) DispatcherQueue.TryEnqueue(()=> { if(!rendering && displayed!=VM.Selected) { FlushEditor();RenderSelection(); } }); };
#if DEBUG
        var args=Environment.GetCommandLineArgs(); var verifyIndex=Array.IndexOf(args,"--verify");
        var appearanceIndex=Array.IndexOf(args,"--verify-appearance133");
        if(appearanceIndex>=0 && appearanceIndex+1<args.Length)_=VerifyAppearance133Async(args[appearanceIndex+1]);
        if(verifyIndex>=0 && verifyIndex+1<args.Length) _=RunVerificationAsync(args[verifyIndex+1]);
        var categoryVerifyIndex=Array.IndexOf(args,"--verify-categories");
        if(categoryVerifyIndex>=0 && categoryVerifyIndex+1<args.Length) _=RunCategoryVerificationAsync(args[categoryVerifyIndex+1]);
        var visualIndex=Array.IndexOf(args,"--verify-visual");
        var strengthIndex=Array.IndexOf(args,"--verify-strength13");
        if(strengthIndex>=0 && strengthIndex+1<args.Length) _=VerifyStrength13Async(args[strengthIndex+1]);
        var archiveIndex=Array.IndexOf(args,"--verify-archive132");
        if(archiveIndex>=0 && archiveIndex+1<args.Length) _=VerifyArchive132Async(args[archiveIndex+1]);
        if(visualIndex>=0 && visualIndex+1<args.Length) _=RunVisualVerificationAsync(args[visualIndex+1]);
        var groundingIndex=Array.IndexOf(args,"--verify-grounding");
        if(groundingIndex>=0 && groundingIndex+1<args.Length) _=RunGroundingDiagnosticAsync(args[groundingIndex+1]);
        var liveIndex=Array.IndexOf(args,"--verify-live");
        if(liveIndex>=0 && liveIndex+1<args.Length) _=RunLiveVerificationAsync(args[liveIndex+1]);
        var abIndex=Array.IndexOf(args,"--verify-token-ab");
        if(abIndex>=0 && abIndex+1<args.Length) _=RunTokenAbVerificationAsync(args[abIndex+1]);
        var manualIndex=Array.IndexOf(args,"--manual-125");
        if(manualIndex>=0&&manualIndex+1<args.Length)_=PrepareManual125Async(args[manualIndex+1]);
        var flashIndex=Array.IndexOf(args,"--verify-no-flash");
        if(flashIndex>=0&&flashIndex+1<args.Length)_=VerifyNoFlashAsync(args[flashIndex+1]);
        var polishIndex=Array.IndexOf(args,"--verify-polish125");
        if(polishIndex>=0&&polishIndex+1<args.Length)_=RunPolish125Async(args[polishIndex+1]);
        var v124Index=Array.IndexOf(args,"--verify-v124");
        if(v124Index>=0 && v124Index+1<args.Length) _=RunV124VerificationAsync(args[v124Index+1]);
        var v123Index=Array.IndexOf(args,"--verify-v123");
        if(v123Index>=0 && v123Index+1<args.Length) _=RunV123VerificationAsync(args[v123Index+1]);
        var v121Index=Array.IndexOf(args,"--verify-v121");
        if(v121Index>=0 && v121Index+1<args.Length) _=RunV121VerificationAsync(args[v121Index+1]);
        var v12Index=Array.IndexOf(args,"--verify-v12");
        if(v12Index>=0 && v12Index+1<args.Length) _=RunV12VerificationAsync(args[v12Index+1]);
        var v115Index=Array.IndexOf(args,"--verify-v115");
        if(v115Index>=0 && v115Index+1<args.Length) _=RunV115VerificationAsync(args[v115Index+1]);
        var v13Index=Array.IndexOf(args,"--verify-v13");
        if(v13Index>=0 && v13Index+1<args.Length) _=RunV13VerificationAsync(args[v13Index+1]);
        var usabilityIndex=Array.IndexOf(args,"--verify-usability");
        if(usabilityIndex>=0 && usabilityIndex+1<args.Length) _=RunUsabilityVerificationAsync(args[usabilityIndex+1]);
        var crashIndex=Array.IndexOf(args,"--verify-crash");
        if(crashIndex>=0 && crashIndex+1<args.Length && VM.Groups.Count==0 && Path.GetFullPath(ViewModels.MainViewModel.DataDirectory).StartsWith(Path.GetFullPath(args[crashIndex+1])+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            DispatcherQueue.TryEnqueue(()=> { CrashJournal.Trace("Verification.BeforeSyntheticCrash");CrashJournal.Current?.Flush();throw new InvalidOperationException("Synthetic crash for isolated diagnostics verification"); });
        var namingVerifyIndex=Array.IndexOf(args,"--verify-naming");
        if(namingVerifyIndex>=0 && namingVerifyIndex+1<args.Length) _=RunNamingVerificationAsync(args[namingVerifyIndex+1]);
#endif
    }
    private void AddShortcut(VirtualKey key, VirtualKeyModifiers modifiers, RoutedEventHandler action)
    {
        var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        shortcut.Invoked += (_, args) => { action(this, new RoutedEventArgs());args.Handled=true; };
        KeyboardAccelerators.Add(shortcut);
    }
    private async Task RunAsync(Func<CancellationToken,Task> task)
    {
        if (VM.Busy) return; FlushEditor(); VM.Busy = true; Notice.Severity = InfoBarSeverity.Informational;
        using var cts = new CancellationTokenSource(); VM.Cancellation = cts;
        try { await task(cts.Token); }
        catch (OperationCanceledException) { VM.Status = "任务已取消。已完成的文件操作保留记录，可恢复或撤销。"; }
        catch (Exception e) { VM.Status = e.Message; Notice.Severity = InfoBarSeverity.Warning; }
        finally { VM.Busy = false; VM.Cancellation = null; VM.Save(); RenderSelection(); _=PrepareAfterImportAsync(VM.BackgroundImport); }
    }
    private void FlushEditor()
    {
        if (rendering || displayed is null || !displayed.Editable) return;
        var oldIdentity=displayed.Confirmed.NamingKey;
        displayed.Confirmed = new() { Brand=BrandEdit.Text.Trim(), Series=SeriesEdit.Text.Trim(), Variant=VariantEdit.Text.Trim(), Body=BodyEdit.Text.Trim(), OfficialName=OfficialNameEdit.Text.Trim(), Generation=GenerationEdit.Text.Trim(), Code=CodeEdit.Text.Trim(), Phase=PhaseEdit.Text.Trim(), Package=PackageEdit.Text.Trim(),ProductionYears=YearsEdit.Text.Trim(),WorldwideLimit=WorldwideLimitEdit.Text.Trim() };
        if(oldIdentity!=displayed.Confirmed.NamingKey && displayed.Verification is not null) { displayed.VerificationHistory.Add(displayed.Verification);displayed.Verification=null; }
        // Archive text is committed exclusively by native UserInput handlers or explicit category selection.
        // A focus/selection transition must not write programmatically loaded or stale text back to the group.
    }
    private void RenderSelection()
    {
        var previousGroup=displayed;
        CloseFolderSuggestions();CloseBrandSuggestions();
        rendering = true;
        try
        {
            displayed = VM.Selected;ScheduleLookahead();if(displayed!=previousGroup)BeginThumbnailTransition(); UpdateModePresentation(); var car = displayed?.Confirmed ?? new();
            BrandEdit.Text=car.Brand; SeriesEdit.Text=car.Series; VariantEdit.Text=car.Variant; BodyEdit.Text=car.Body;OfficialNameEdit.Text=car.OfficialName;
            GenerationEdit.Text=car.Generation; CodeEdit.Text=car.Code; PhaseEdit.Text=car.Phase; PackageEdit.Text=car.Package;
            YearsEdit.Text=car.ProductionYears;
            WorldwideLimitEdit.Text=car.WorldwideLimit;
            FolderEdit.Text=displayed?.FolderName ?? ""; TargetBrandEdit.Text=displayed?.TargetBrand ?? ""; RuleText.Text=displayed?.AppliedRule ?? "";
            ToolTipService.SetToolTip(RuleText,RuleText.Text);
            RootText.Text = VM.State.Settings.ArchiveRoot.Length > 0 ? VM.State.Settings.ArchiveRoot : "尚未选择归档根目录";

            if(!ReferenceEquals(PhotoList.ItemsSource,displayed?.Photos)) PhotoList.ItemsSource = displayed?.Photos;
            if (displayed is not null && !GroupList.SelectedItems.Contains(displayed)) GroupList.SelectedItem = displayed;
            currentPhoto = displayed?.Photos.FirstOrDefault(p=>p.Id==displayed.LastViewedId) ?? displayed?.Photos.FirstOrDefault(p => p.Id == displayed.RepresentativeId) ?? displayed?.Photos.FirstOrDefault();
            PhotoList.SelectedItem = currentPhoto;
            var result = displayed?.Suggestion;
            VerificationText.Text=displayed?.Archived==true?"已归档":result is not null?"AI识别完成":displayed?.State.Contains("网页 JSON")==true?"JSON 已填充":"尚未识别";
            ObservationsText.Text = result?.Observations ?? "";
            UncertaintyText.Text = result is null ? "" : result.Uncertainties + (result.Alternatives.Count > 0 ? "\n备选："+string.Join("；",result.Alternatives) : "");
            ResearchText.Text = result?.Research ?? ""; QueriesText.Text = result is null ? "" : "实际搜索词：\n"+string.Join("\n",result.Queries);
            SourceList.ItemsSource = result?.Sources;
            UsageText.Text = result is null ? "" : $"{result.Model}\n输入 {RecognitionUsage(result,"total_input_tokens")} / 输出 {RecognitionUsage(result,"total_output_tokens")} / 思考 {result.ThinkingTokens?.ToString()??"未知"} tokens\n实际搜索 {result.SearchCount?.ToString()??"未知"} 次 · {result.ActualSearch}\n{result.CreatedAt:yyyy-MM-dd HH:mm}{RecognitionRoundDetails(result)}";
            if(displayed!=previousGroup || result?.SearchSuggestionsHtml.Length is null or 0)SearchWidgetExpander.IsExpanded=false;
            SearchWidgetExpander.Visibility = result?.SearchSuggestionsHtml.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            RenderVerification();
            UpdateExistingCategories();
            UpdateTargetPath();
        }
        finally { rendering = false;UpdateMergeSelection();UpdateThumbnailSelectionActions();RefreshActionPresentation(); }
        _ = RefreshCategoryCatalogAsync();
        if(displayed!=previousGroup) {FocusCurrentGroup();FadeThumbnailsAsync(displayed,thumbnailTransitionVersion).Forget(VM);}
        ObservePreviewAsync(currentPhoto).Forget(VM);
    }
    private async void SearchWidget_Expanded(Expander sender,ExpanderExpandingEventArgs args)
    {
        await Task.Yield();
        if(displayed?.Suggestion is {SearchSuggestionsHtml.Length:>0} result)await ShowWidgetAsync(result.SearchSuggestionsHtml);
    }
    private async Task ShowWidgetAsync(string html)
    {
        var owner=displayed;
        try
        {
            CrashJournal.Trace("SearchWidget.Initialize",owner?.Id);
            await SearchWidget.EnsureCoreWebView2Async();
            if(categoryClosed || owner!=displayed || !SearchWidgetExpander.IsExpanded)return;
            if (!widgetReady)
            {
                widgetReady = true; SearchWidget.CoreWebView2.Settings.IsScriptEnabled = false;
                SearchWidget.CoreWebView2.Settings.AreDevToolsEnabled = false;
                SearchWidget.CoreWebView2.NavigationStarting += async (_, args) =>
                {
                    if (args.Uri.StartsWith("about:",StringComparison.OrdinalIgnoreCase)) return;
                    args.Cancel = true;
                    if (Uri.TryCreate(args.Uri,UriKind.Absolute,out var uri) && uri.Scheme is "http" or "https")
                        try {await Launcher.LaunchUriAsync(uri);}catch(Exception error){CrashJournal.Fault("SearchWidget.Link",error);}
                };
            }
            SearchWidget.NavigateToString("<!doctype html><html><head><meta charset='utf-8'><meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; style-src 'unsafe-inline'; img-src https: data:;\"></head><body>"+html+"</body></html>");
        }
        catch(Exception error) { CrashJournal.Fault("SearchWidget.Unavailable",error,owner?.Id);if(owner==displayed && !categoryClosed){SearchWidgetExpander.Visibility = Visibility.Collapsed; VM.Status = "搜索建议组件无法显示；来源链接仍可查看。请检查 WebView2 Runtime。";} }
    }
    private int animatedPreviewVersion=-1;
    private string loadedPhotoId="";
    private bool previewLoading;
#if DEBUG
    private Task? previewReadinessGate;
#endif
    private async Task FadeThumbnailsAsync(PhotoGroup? group,int version)
    {
        await NextLayoutFrameAsync();
        for(var i=0;i<30&&version==thumbnailTransitionVersion&&group is {Photos.Count:>0}&&!VisualDescendants(PhotoList).OfType<Image>().Any(image=>image.Source is BitmapImage {PixelHeight:>0});i++)await Task.Delay(16);
        if(version==thumbnailTransitionVersion)await FinishThumbnailTransitionAsync(version);
    }
    private Task? nextLayoutFrame;
    private Task NextLayoutFrameAsync()=>nextLayoutFrame ??= WaitForLayoutFrameAsync();
    private async Task WaitForLayoutFrameAsync()
    {
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void frame(object? sender,object args)=>ready.TrySetResult();
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering+=frame;
        try {await Task.WhenAny(ready.Task,Task.Delay(200));}
        finally {Microsoft.UI.Xaml.Media.CompositionTarget.Rendering-=frame;nextLayoutFrame=null;}
    }
    private void RevealPhoto() {if(animatedPreviewVersion==previewVersion)return;animatedPreviewVersion=previewVersion;FinishPreviewTransitionAsync(previewVersion).Forget(VM);}
    private async Task ObservePreviewAsync(Photo? photo)
    {
        var owner=displayed?.Id;
        try {await ShowPhotoAsync(photo);}
        catch(OperationCanceledException) { }
        catch(Exception error){CrashJournal.Fault("Preview.Switch",error,owner);throw;}
    }
    private readonly SemaphoreSlim previewDecodeGate=new(2,2);
    private async Task<BitmapImage> ReadPreviewBitmapAsync(string path,string? owner,int version,CancellationToken ct,bool original=false,int edge=int.MaxValue)
    {
        await previewDecodeGate.WaitAsync(ct);
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenReadAsync();
            ct.ThrowIfCancellationRequested();
            var bitmap=new BitmapImage();
            if(original)
            {
                var decoder=await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
                ct.ThrowIfCancellationRequested();
                stream.Seek(0);
                // Explicit physical decode prevents XAML from sizing the texture to the unzoomed control.
                bitmap.DecodePixelType=DecodePixelType.Physical;
                if(decoder.OrientedPixelWidth>=decoder.OrientedPixelHeight)
                    bitmap.DecodePixelWidth=(int)Math.Min(edge,decoder.OrientedPixelWidth);
                else bitmap.DecodePixelHeight=(int)Math.Min(edge,decoder.OrientedPixelHeight);
            }
            CrashJournal.Trace(original?"Preview.Original.Open":"Preview.Bitmap.Open",owner,version);
            // Complete the native decode before disposing its stream, even on a group switch.
            await bitmap.SetSourceAsync(stream);
            ct.ThrowIfCancellationRequested();
            CrashJournal.Trace("Preview.Bitmap.Decoded",owner,version);
            return bitmap;
        }
        finally {previewDecodeGate.Release();}
    }
    private async Task<BitmapImage> LoadSharpPreviewAsync(Photo photo, string? owner, int version, CancellationToken ct)
    {
        if (!PhotoService.IsVideo(photo))
        {
            try
            {
                try
                {
                    if (HasFrame(photo)) return await UnpackAsync(packedFrames[photo.Id].Data);
                    if (pendingFrames.TryGetValue(photo.Id, out var job) && job.Path == photo.Path)
                        return await UnpackAsync(await job.Job.WaitAsync(ct));
                    if (photo.PreviewPath.EndsWith("-preview-v4.png", StringComparison.OrdinalIgnoreCase)
                        && await Task.Run(() => File.Exists(photo.PreviewPath), ct))
                        return await ReadPreviewBitmapAsync(photo.PreviewPath, owner, version, ct);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    CrashJournal.Fault("Preview.Unpack", error, owner);
                }
                return await ReadPreviewBitmapAsync(photo.Path, owner, version, ct, true, PreviewEdge);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                CrashJournal.Fault("Preview.SourceDecode", error, owner);
            }
        }
        var path = await VM.Images.EnsurePreviewAsync(photo, ct);
        ct.ThrowIfCancellationRequested();
        if (path.Length == 0) throw new IOException(photo.Error);
        return await ReadPreviewBitmapAsync(path, owner, version, ct);
    }
    private async Task ShowPhotoAsync(Photo? photo)
    {
        if(photo is not null && loadedPhotoId==photo.Id && (MainImage.Source is not null || previewLoading)) {DrawSavedCrop();return;}
        ResetWheel();
        loadedPhotoId=photo?.Id??"";previewLoading=photo is not null;
        previewCancellation?.Cancel();previewCancellation?.Dispose();previewCancellation=new();var ct=previewCancellation.Token;
        var version=++previewVersion;
        var owner=displayed?.Id;
        CrashJournal.Trace("Preview.Switch.Begin",owner,version);
        // Start the request while the previous viewport is still being composited.
        var load = photo is not null && !TryReadyPreview(photo, out _)
            ? LoadSharpPreviewAsync(photo, owner, version, ct) : null;
        if (load is not null) _ = load.ContinueWith(t => _ = t.Exception,
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        if(drawing){drawing=false;PreviewHost.ReleasePointerCaptures();}
        PreviewHost.IsHitTestVisible=false;
        try
        {
            if(photo is not null)await BeginPreviewTransitionAsync(version);else ClearTransition(PreviewTransitionCover);
        }
        catch(Exception error)
        {
            CrashJournal.Fault("Preview.Transition",error,owner);
            if(version==previewVersion)ClearTransition(PreviewTransitionCover);
        }
        if(categoryClosed||version!=previewVersion||ct.IsCancellationRequested)return;
        originalPreviewId=null;MainImage.Visibility=Visibility.Visible;PreviewZoom.ChangeView(0,0,1,true);VideoPlayer.MediaPlayer?.Pause();VideoPlayer.Source=null;VideoPlayer.Visibility=Visibility.Collapsed;
        CropOutline.Visibility = Visibility.Collapsed;
        PhotoCaption.Text = photo is null ? "支持拖入 JPG、PNG、WebP、HEIC/HEIF" : photo.Caption + (photo.Excluded ? " · 已排除" : "");
        if (photo is null) {ClearTransition(PreviewTransitionCover); PreviewHost.IsHitTestVisible=true;MainImage.Source = null; EmptyPreview.Visibility = Visibility.Visible; EmptyPreview.Text = "拖入一组照片，或批量导入文件夹"; return; }
        PreviewHost.IsHitTestVisible=false;
        EmptyPreview.Visibility=MainImage.Source is null?Visibility.Visible:Visibility.Collapsed;EmptyPreview.Text=photo.Error.Length>0?photo.Error:"正在加载预览…";
        try
        {
#if DEBUG
            if (previewReadinessGate is { } gate) await gate.WaitAsync(ct);
#endif
            var video = PhotoService.IsVideo(photo);
            var cached = TryReadyPreview(photo, out var image);
            if (!cached)
            {
                _ = ShowLoadingIfSlowAsync(version, ct);
                image = await (load ?? LoadSharpPreviewAsync(photo, owner, version, ct));
            }
            if (version != previewVersion || categoryClosed) return;
            while(drawing && version==previewVersion)await Task.Delay(16,ct);if(version!=previewVersion)return;
            if (!cached && !video) RememberPreview(photo, image);
            MainImage.Source = image;
            previewLoading = false;
            EmptyPreview.Visibility = Visibility.Collapsed;
            await NextLayoutFrameAsync();if(version!=previewVersion)return;RevealPhoto();CrashJournal.Trace("Preview.Image.Ready",owner,version);
            if(PhotoService.IsVideo(photo)) { VideoPlayer.Source=Windows.Media.Core.MediaSource.CreateFromUri(new Uri(photo.Path));VideoPlayer.Visibility=Visibility.Visible;MainImage.Visibility=Visibility.Collapsed;if(VideoPlayer.MediaPlayer is { } player) { player.AutoPlay=false;player.PlaybackSession.Position=TimeSpan.FromSeconds(photo.VideoPositionSeconds); } }
            PhotoCaption.Text=photo.Caption; EmptyPreview.Visibility = Visibility.Collapsed; DrawSavedCrop();
            if(photo.Asset is not null) VM.SaveAsset(photo.Asset);
            if (!video && string.IsNullOrWhiteSpace(photo.PreviewPath))
                _ = PreservePreviewWhenIdleAsync(photo, ct);
        }
        catch(OperationCanceledException) { }
        catch(Exception error) { CrashJournal.Fault("Preview.Decode",error,owner);if (version == previewVersion) {ClearTransition(PreviewTransitionCover); MainImage.Source = null; EmptyPreview.Visibility = Visibility.Visible; EmptyPreview.Text = photo.Error.Length>0?photo.Error:"预览暂不可用，可重选照片重试；原图未修改。"; } }
        finally {if(!categoryClosed && version==previewVersion){previewLoading=false;PreviewHost.IsHitTestVisible=true;DrawSavedCrop();}}
    }
    private async Task ShowLoadingIfSlowAsync(int version, CancellationToken ct)
    {
        try
        {
            await Task.Delay(220, ct);
            if (categoryClosed || version != previewVersion || !previewLoading || animatedPreviewVersion == version) return;
            ClearTransition(PreviewTransitionCover);
            MainImage.Source = null;
            CropOutline.Visibility = Visibility.Collapsed;
            EmptyPreview.Text = "正在加载高清预览…";
            EmptyPreview.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) { }
    }

    private async Task PreservePreviewWhenIdleAsync(Photo photo, CancellationToken ct)
    {
        try
        {
            await Task.Delay(1500, ct);
            if ((await VM.Images.EnsurePreviewAsync(photo, ct)).Length > 0 && photo.Asset is { } asset)
                VM.SaveAsset(asset);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { CrashJournal.Fault("Preview.Persist", error); }
    }

    private void Group_Changed(object sender, SelectionChangedEventArgs e)
    {
        TrackMergeSelection(e);
        UpdateMergeSelection();
        if (rendering) return;
        var group = e.AddedItems.OfType<PhotoGroup>().LastOrDefault(); if (group is null || group == displayed) return;
        editorSaveTimer.Stop();FlushEditor();if(displayed is {Editable:true}) VM.SaveGroup(displayed);
        var firstTouch=!group.UserTouched;
        VM.MarkTouched(group);VM.Selected=group;
        if(firstTouch && !group.IsWorking)VM.SaveGroup(group);
        RenderSelection();
    }
    private void Photo_Changed(object sender, SelectionChangedEventArgs e)
    {
        foreach(var changedPhoto in e.RemovedItems.OfType<Photo>().Concat(e.AddedItems.OfType<Photo>())) UpdateThumbnailCaptionSelection(changedPhoto);
        if(lastThumbnailSelection is null || !PhotoList.SelectedItems.Contains(lastThumbnailSelection))
            lastThumbnailSelection=e.AddedItems.OfType<Photo>().LastOrDefault();
        UpdateThumbnailSelectionActions();
        if (rendering) return;
        FocusCurrentGroup();
        var photo = e.AddedItems.OfType<Photo>().LastOrDefault(); if (photo is not null && displayed is not null) { currentPhoto = photo;VM.SelectPhoto(displayed,photo);ObservePreviewAsync(photo).Forget(VM); }
    }
    private void Editor_Changed(object sender,TextChangedEventArgs e) { if(!initialized || rendering || displayed?.Editable!=true) return;CrashJournal.Trace("Editor.Change",displayed.Id);var before=VM.CaptureEdits([displayed]);FlushEditor();VM.RecordEdits(before,new(){displayed.Id},true);if(ReferenceEquals(sender,TargetBrandEdit)) { CloseFolderSuggestions();UpdateExistingCategories();UpdateTargetPath(); } VM.MarkTouched(displayed);editorSaveTimer.Stop();editorSaveTimer.Start(); }
    private void Existing_Changed(object sender, SelectionChangedEventArgs e) { if (!rendering && displayed?.Editable==true && ExistingBox.SelectedItem is string name) { ApplyCategory(new(TargetBrandEdit.Text.Trim(),name,"",true)); } }
    private void TargetBrand_LostFocus(object sender,RoutedEventArgs e)
    {
        if(rendering) return;
        try { FlushEditor(); UpdateExistingCategories();UpdateTargetPath(); VM.Save(); }
        catch(Exception error) { VM.Status=error.Message; }
    }

    private async Task<IReadOnlyList<string>> PickPhotosAsync()
    {
        var picker = new FileOpenPicker { ViewMode = PickerViewMode.Thumbnail }; WinRT.Interop.InitializeWithWindow.Initialize(picker,WindowHandle);
        foreach (var ext in PhotoService.Extensions) picker.FileTypeFilter.Add(ext);
        return (await picker.PickMultipleFilesAsync()).Select(f=>f.Path).ToList();
    }
    private async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker(); picker.FileTypeFilter.Add("*"); WinRT.Interop.InitializeWithWindow.Initialize(picker,WindowHandle);
        return (await picker.PickSingleFolderAsync())?.Path;
    }
    private async void ImportGroup_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct => { var paths=await PickPhotosAsync(); if(paths.Count>0) await VM.ImportAsync(paths,true,ct); });
    private async void ImportBatch_Click(object sender, RoutedEventArgs e) => await RunAsync(async ct => {
        var folder=await PickFolderAsync();if(folder is null || !await BatchOptionsAsync()) return;
        var includeVideos=VM.State.Settings.ImportVideos;
        var files=await Task.Run(()=>Directory.EnumerateFiles(folder).Where(path=>includeVideos || !PhotoService.IsVideo(new Photo {Path=path})).ToList(),ct);await VM.ImportAsync(files,false,ct);
    });
    private async Task<bool> BatchOptionsAsync()
    {
        var gap=new NumberBox { Header="时间分组间隔（秒）",Value=VM.State.Settings.GroupGapSeconds,Minimum=1,Maximum=3600,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Compact };
        var videos=new ToggleSwitch {Header="导入视频",IsOn=VM.State.Settings.ImportVideos};
        var options=new StackPanel {Spacing=16};options.Children.Add(gap);options.Children.Add(videos);
        if(await DialogAsync("批量导入",options,"导入",null,"取消")!=ContentDialogResult.Primary) return false;
        if(double.IsNaN(gap.Value)) throw new ArgumentException("请填写有效的分组间隔。");VM.State.Settings.ImportVideos=videos.IsOn;VM.State.Settings.GroupGapSeconds=(int)gap.Value;VM.SaveHeader();return true;
    }
    private void DeleteImportedGroup_Click(object sender,RoutedEventArgs e)=>ExecuteCommand("removeGroups",sender,e);
    private async Task RemoveGroupsCoreAsync()
    {
        if(VM.Busy) return;
        await DismissContextAsync();var groups=GroupList.SelectedItems.OfType<PhotoGroup>().Distinct().ToList();
        if(groups.Count==0 || groups.Any(group=>group.IsWorking)) return;
        var names=string.Join("\n",groups.Take(8).Select(group=>"• "+group.Title));
        if(groups.Count>8) names+=$"\n…以及另外 {groups.Count-8} 个分组";
        var confirmation=new TextBlock
        {
            Text=$"将从分组列表和本地记录中移除选中的 {groups.Count} 个分组：\n{names}\n\n不会删除源照片或已归档目录，也不会影响其他分组。删除后无法通过本应用撤销这些分组的归档。",
            TextWrapping=TextWrapping.Wrap
        };
        if(!await ConfirmAsync("removeGroups","删除选中分组",confirmation,"删除")) return;
        try { editorSaveTimer.Stop();FlushEditor();VM.RemoveGroups(groups);RenderSelection(); }
        catch(Exception error) { VM.Status=error.Message; }
    }
    private async void DeleteSelectedArchivedGroups_Click(object sender,RoutedEventArgs e)
    {
        if(VM.Busy) return;
        var groups=SelectedGroups().Where(group=>group.Archived).ToList();
        if(groups.Count==0) return;
        var confirmation=new TextBlock
        {
            Text=$"将移除选中的 {groups.Count} 个已归档分组记录。不会删除原照片或已归档目录。移除后，无法再通过本应用撤销这些分组的归档。",
            TextWrapping=TextWrapping.Wrap
        };
        if(!await ConfirmAsync("clearArchived","清理选中的已归档记录",confirmation,"清理")) return;
        try { editorSaveTimer.Stop();FlushEditor();VM.RemoveGroups(groups);RenderSelection(); }
        catch(Exception error) { VM.Status=error.Message; }
    }
    private async void ChooseRoot_Click(object sender, RoutedEventArgs e) => await RunAsync(async _ => { var root=await PickFolderAsync(); if(root is not null) { VM.State.Settings.ArchiveRoot=root; VM.Save(); VM.Status="归档根目录已选择；已有目录不会被重命名。"; } });
    private void Page_DragOver(object sender, DragEventArgs e) { if(!VM.Busy && e.DataView.Contains(StandardDataFormats.StorageItems)) { e.AcceptedOperation=DataPackageOperation.Copy; e.DragUIOverride.Caption="导入照片（原图暂不移动）"; } }
    private async void Page_Drop(object sender, DragEventArgs e)
    {
        if(VM.Busy || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral=e.GetDeferral();
        try
        {
            var items=await e.DataView.GetStorageItemsAsync(); var paths=new List<string>();
            foreach(var item in items) { if(item is StorageFile f) paths.Add(f.Path); else if(item is StorageFolder folder) paths.AddRange(Directory.EnumerateFiles(folder.Path)); }
            var choice=await DialogAsync("如何导入这些照片？",new TextBlock { Text="同一辆车请选择“一组”；包含多辆车请选择“批量分组”。",TextWrapping=TextWrapping.Wrap },"作为一组","批量分组","取消");
            if(choice!=ContentDialogResult.None && (choice==ContentDialogResult.Primary || await BatchOptionsAsync())) await RunAsync(ct=>VM.ImportAsync(paths,choice==ContentDialogResult.Primary,ct));
        }
        catch(Exception error) { VM.Status=error.Message; }
        finally { deferral.Complete(); }
    }
    private void Recognize_Click(object sender,RoutedEventArgs e)=>ExecuteCommand("recognize",sender,e);
    private void Deep_Click(object sender,RoutedEventArgs e)=>ExecuteCommand("verify",sender,e);
    private async Task QueryGroupAsync(bool deep)
    {
        try { CapturePreviewVideoPosition();FlushEditor();var group=RequireGroup();if(!group.Editable) throw new InvalidOperationException("本组正在执行任务或已归档。");if(deep && group.Confirmed.Series.Length==0 && group.Confirmed.Variant.Length==0) throw new InvalidOperationException("请先AI识别或填写待查证车型。");var settings=VM.CaptureSettings();var before=VM.CaptureEdits([group]);VM.SaveGroup(group);await VM.RunGroupAsync(group,deep?"深入查证":"联网识别",false,ct=>VM.RecognizeAsync(group,deep,ct,settings));if (group.TaskState==GroupTaskState.Completed) VM.RecordEdits(before,new() {group.Id});if(VM.Selected==group && narrowLayout && group.Suggestion is not null) PaneBox.SelectedIndex=2; }
        catch(Exception error) { VM.Status=error.Message; }
    }
    private void Cancel_Click(object sender,RoutedEventArgs e) { if(VM.Selected is not null) VM.Tasks.Cancel(VM.Selected.Id); }
    private PhotoGroup RequireGroup() => VM.Selected ?? throw new InvalidOperationException("请先导入并选择一组照片。");
    private async void Generate_Click(object sender,RoutedEventArgs e)
    {
        try { FlushEditor();var group=RequireGroup();var revision=group.Revision;await VM.PrepareNamingGuideAsync();if(group.Revision!=revision || !group.Editable) { VM.Status="分组已改变，请重新生成名称。";return; }var before=VM.CaptureEdits([group]);group.PreviousFolderName=group.FolderName;VM.GenerateName(group);VM.RecordEdits(before,new(){group.Id});VM.SaveGroup(group);if(VM.Selected==group) RenderSelection(); }
        catch(Exception error) { VM.Status="本地命名失败："+error.Message; }
    }
    private void RestoreName_Click(object sender,RoutedEventArgs e) => LocalAction(()=> { var g=RequireGroup();if(!g.Editable || g.PreviousFolderName.Length==0) return;var old=g.FolderName;g.FolderName=g.PreviousFolderName;g.PreviousFolderName=old;g.ManualName=true;VM.SaveGroup(g); });
    private async void Duplicate_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            var groups=SelectedGroups();
            if(groups.Length==0 || groups.Any(g=>!CanDuplicateGroup(g)))return;
            FlushEditor();
            var results=await Task.WhenAll(groups.Select(async group=>
            {
                try {return (Copy:await VM.DuplicateAsync(group,select:groups.Length==1),Error:(Exception?)null);}
                catch(Exception error){return (Copy:(PhotoGroup?)null,Error:error);}
            }));
            var copiedIds=results.Where(result=>result.Copy is not null).Select(result=>result.Copy!.Id).ToHashSet();
            if(copiedIds.Count>0)VM.RecordEdits([],copiedIds);
            if(results.FirstOrDefault(result=>result.Error is not null).Error is {} failure)
                VM.Status=$"已复制 {copiedIds.Count}/{groups.Length} 组 · {failure.Message}";
        }
        catch(Exception error) { VM.Status=error.Message; }
    }
    private bool mergingGroups;
    private async void Merge_Click(object sender,RoutedEventArgs e)
    {
        if(mergingGroups)return;
        var groups=SelectedGroups();
        try
        {
            mergingGroups=true;
            await DismissContextAsync();
            if(!CanMergeGroups(groups) || groups.Any(group=>!VM.Groups.Contains(group)))
                throw new InvalidOperationException("请选择至少两个待归档分组，或一个已归档分组和一个待归档分组。");
            if(ArchiveMergePair(groups) is { } pair)
            {
                await ArchiveIntoGroupAsync(pair.Pending,pair.Archived);
                return;
            }
            await AnimateMergeAsync(groups,()=>
            {
                if(groups.Any(group=>!group.Editable || !VM.Groups.Contains(group)))
                    throw new InvalidOperationException("分组已改变，请重新合并。");
                FlushEditor();
                var before=VM.CaptureEdits(groups);
                VM.Merge(groups);
                VM.RecordEdits(before,groups.Select(group=>group.Id).ToHashSet());
                RenderSelection();
            });
        }
        catch(Exception error){VM.Status=error.Message;}
        finally{mergingGroups=false;}
    }
    private async Task ArchiveIntoGroupAsync(PhotoGroup pending,PhotoGroup archived)
    {
        FlushEditor();
        var revision=VM.SelectionRevision;
        await VM.RunGroupAsync(pending,"归档",true,async ct=>
        {
            if(!VM.Groups.Contains(archived) || archived is not {Archived:true,IsWorking:false,FilesPending:false})
                throw new InvalidOperationException("目标分组已改变，请重新选择。");
            var job=(await VM.ReadArchiveJobsAsync(archived.Id))
                .FirstOrDefault(job=>job.Direction=="Archive" && job.Status=="Completed");
            if(job?.Entries.FirstOrDefault()?.Destination is not {Length:>0} path || !Path.IsPathFullyQualified(path))
                throw new InvalidOperationException("找不到目标分组的原归档记录。");
            var directory=Path.GetDirectoryName(path)!;
            var brandDirectory=Path.GetDirectoryName(directory);
            var root=Path.GetDirectoryName(brandDirectory);
            if(root is null || job.Entries.Any(entry=>!string.Equals(Path.GetDirectoryName(entry.Destination),directory,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("目标分组没有唯一的归档目录。");
            var brand=Path.GetFileName(brandDirectory)!;
            var folder=Path.GetFileName(directory);
            await VM.ArchiveAsync(pending,ct,root,brand,folder,
                (duplicate,token)=>ConfirmArchiveDuplicateAsync(pending,duplicate,token),
                autoAdvance:false,requireExistingDirectory:true);
            if(!pending.Archived)return;
            pending.TargetBrand=brand;
            pending.FolderName=folder;
            pending.ManualTargetBrand=true;
            pending.ManualName=true;
            pending.AppliedRule="沿用所选归档目录";
            VM.SaveGroup(pending);
            VM.Status=$"已移入 {brand} / {folder}。";
        });
        if(categoryClosed)return;
        if(pending.Archived)VM.AdvanceAfterArchive(pending,revision);
        else if(pending.LastError.Length>0)VM.Status=pending.LastError;
    }
    private void Split_Click(object sender,RoutedEventArgs e) {var group=RequireGroup();var photos=PhotoList.SelectedItems.OfType<Photo>().ToList();LocalAction(()=>VM.Split(group,photos));}
    private void Exclude_Click(object sender,RoutedEventArgs e) => LocalAction(()=> { var g=RequireGroup(); if(!g.Editable) throw new InvalidOperationException("本组暂不可编辑。"); foreach(var p in PhotoList.SelectedItems.OfType<Photo>()) p.Excluded=!p.Excluded;VM.MarkTouched(g); InvalidateEvidence(g,"照片范围已改变"); });
    private void Representative_Click(object sender,RoutedEventArgs e) => LocalAction(()=> { if(currentPhoto is not null) { RequireGroup().RepresentativeId=currentPhoto.Id; VM.Status="代表图已设置；识别时优先使用这张照片。"; } });
    private async void OpenPhoto_Click(object sender,RoutedEventArgs e) => await RunAsync(async _=> { if(currentPhoto is not null) await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(currentPhoto.Path)); });
    private void Previous_Click(object sender,RoutedEventArgs e)=>ExecuteCommand("previous",sender,e);
    private void Next_Click(object sender,RoutedEventArgs e)=>ExecuteCommand("next",sender,e);
    private void LocalAction(Action action,bool record=true)
    {
        if(activeContextMenu is { } menu)
        {
            var owner=VM.Selected;
            void Closed(object? sender,object args)
            {
                menu.Closed-=Closed;
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>{if(VM.Selected==owner)LocalAction(action,record);else VM.Status="分组已切换，请重新操作。";});
            }
            menu.Closed+=Closed;menu.Hide();return;
        }
        CrashJournal.Trace("UI."+action.Method.Name,displayed?.Id);editorSaveTimer.Stop();FlushEditor();
        try { var ids=VM.Groups.Select(g=>g.Id).ToHashSet();var targets=GroupList.SelectedItems.OfType<PhotoGroup>().Concat(displayed is null?[]:new[]{displayed}).Distinct().ToArray();var before=record?VM.CaptureEdits(targets):null;if(displayed is not null) VM.SaveGroup(displayed);action();if(before is not null) VM.RecordEdits(before,targets.Select(g=>g.Id).Concat(VM.Groups.Where(g=>!ids.Contains(g.Id)).Select(g=>g.Id)).ToHashSet());if(VM.Selected is not null) VM.SaveGroup(VM.Selected); RenderSelection(); } catch(Exception e) { VM.Status=e.Message; Notice.Severity=InfoBarSeverity.Warning; }
    }
    private async void Learn_Click(object sender,RoutedEventArgs e)
    {
        if(VM.Busy) return;
        try { FlushEditor(); var g=RequireGroup(); NamingService.SafeSegment(g.FolderName); if(g.Confirmed.Brand.Length==0 || g.Confirmed.Series.Length==0) throw new InvalidOperationException("学习前请填写品牌、车系和目录名称。"); var rules=await VM.LearnAsync([g],true); VM.Status="已记住此车型名称。"; await ConsiderRuleAsync(rules); if(VM.Selected==g)RenderSelection(); } catch(Exception error) { VM.Status=error.Message; }
    }
    private async Task ConsiderRuleAsync(IReadOnlyList<LocalNamingRule> rules)
    {
        foreach(var rule in rules.Where(r=>r.Conflict.Length==0))
            if(await ConfirmAsync("learnRule","采用这条本地命名习惯？",Paragraph(rule.Description+"\n依据 "+rule.SampleIds.Count+" 条已确认样本。只影响相应范围，可在命名学习中撤回。"),"采用","稍后处理"))
            {
                if(VM.State.LocalNamingRules.FirstOrDefault(current=>current.Id==rule.Id) is not {} current)continue;
                LocalNamingLearning.ValidateRule(current);current.Approved=true;LocalNamingLearning.Reconcile(VM.State);VM.SaveHeader();
            }
    }
    private void Archive_Click(object sender,RoutedEventArgs e)=>ExecuteCommand("archive",sender,e);
    private async Task ArchiveCoreAsync()
    {
        FlushEditor();
        try
        {
            var group=RequireGroup();
            if(group.Archived) {await UndoSelectedMoveAsync(group);return;}
            await ArchiveGroupsAsync([group]);
        }
        catch(Exception error) { VM.Status=error.Message; Notice.Severity=InfoBarSeverity.Warning; }
    }
    private async void ArchiveGroups_Click(object sender,RoutedEventArgs e)
    {
        try {FlushEditor();await ArchiveGroupsAsync(SelectedGroups());}
        catch(Exception error) {VM.Status=error.Message;Notice.Severity=InfoBarSeverity.Warning;}
    }
    private async Task ArchiveGroupsAsync(IReadOnlyList<PhotoGroup> groups)
    {
        var root=VM.State.Settings.ArchiveRoot;
        if(!Path.IsPathFullyQualified(root))throw new InvalidOperationException("请先选择归档根目录。");
        if(groups.Count==0 || groups.Any(group=>!VM.Groups.Contains(group) || !group.Editable))
            throw new InvalidOperationException("请选择可归档的分组。");
        var targets=groups.Select(group=>(Group:group,Brand:NamingService.SafeSegment(group.TargetBrand),Folder:NamingService.SafeSegment(group.FolderName))).ToArray();
        var owner=VM.Selected;
        var revision=VM.SelectionRevision;
        await Task.WhenAll(targets.Select(target=>VM.RunGroupAsync(target.Group,"归档",true,ct=>
            VM.ArchiveAsync(target.Group,ct,root,target.Brand,target.Folder,
                (duplicate,token)=>ConfirmArchiveDuplicateAsync(target.Group,duplicate,token),autoAdvance:false))));
        if(categoryClosed)return;
        var completed=groups.Where(group=>group.Archived).ToArray();
        if(owner is not null && completed.Contains(owner))VM.AdvanceAfterArchive(owner,revision);
        if(completed.Length>0)FinishArchiveMaintenanceAsync(root,completed).Forget(VM);
        if(groups.Count>1)
        {
            VM.Status=$"归档完成 {completed.Length}/{groups.Count} 组";
            var failure=groups.FirstOrDefault(group=>group.LastError.Length>0);
            if(failure is not null)VM.Status+=" · "+failure.LastError;
        }
        if (completed.Length>0) await VM.ReportPendingBrandCatalogWritesAsync();
    }
    private async Task FinishArchiveMaintenanceAsync(string root,PhotoGroup[] completed)
    {
        try
        {
            var proposals=await VM.LearnAsync(completed,false);
            if(!categoryClosed && proposals.Any(rule=>rule.Conflict.Length==0) && VM.State.Settings.Learning==LearningMode.ConfirmRules)
                VM.Status="归档已完成 · 有命名规则待确认，可在「命名学习」查看。";
            await RefreshGuideAfterArchiveAsync(root);
        }
        catch(OperationCanceledException) { }
    }
    private void OnGroupUpdated(PhotoGroup group)
    {
        var finished=group.TaskState is GroupTaskState.Completed or GroupTaskState.Failed or GroupTaskState.Canceled;
        if(finished && group.TaskKind is "归档" or "恢复归档" or "撤销") ScheduleArchiveCatalogRefreshAsync().Forget(VM);
        if(GroupList.SelectedItems.Contains(group))UpdateMergeSelection();
        if(VM.Selected!=group)return;
        RefreshActionPresentation();UpdateThumbnailSelectionActions();
        if(finished)DispatcherQueue.TryEnqueue(()=>{if(!categoryClosed && VM.Selected==group)RenderSelection();});
    }
    private int archiveGuideRefresh;
    private async Task RefreshGuideAfterArchiveAsync(string root)
    {
        var version=++archiveGuideRefresh;
        await Task.Delay(500);
        if(categoryClosed || version!=archiveGuideRefresh || !root.Equals(VM.State.Settings.ArchiveRoot,StringComparison.OrdinalIgnoreCase))return;
        await VM.EnsureNamingGuideAsync(true);
        if(!categoryClosed && version==archiveGuideRefresh)await RefreshCategoryCatalogAsync(true);
    }
    private void Undo_Click(object sender,RoutedEventArgs e)=>ExecuteCommand("undoArchive",sender,e);
    private ContentDialog? archiveDuplicateDialog;
    private async Task<ArchiveDuplicateChoice> ConfirmArchiveDuplicateAsync(PhotoGroup group,ArchiveDuplicate duplicate,CancellationToken ct)
    {
        while (!categoryClosed && ModalOpen()) await Task.Delay(70,ct);
        ct.ThrowIfCancellationRequested();
        if (categoryClosed || XamlRoot is null) return ArchiveDuplicateChoice.Cancel;

        CloseAllSuggestions();
        var warning=new StackPanel { Orientation=Orientation.Horizontal, Spacing=8 };
        warning.Children.Add(new FontIcon {Glyph="\uE7BA",FontSize=16});
        warning.Children.Add(Paragraph("待移动文件与已有文件的内容相同。"));
        var compare=new Grid {ColumnSpacing=14};
        compare.ColumnDefinitions.Add(new ColumnDefinition());
        compare.ColumnDefinitions.Add(new ColumnDefinition());
        var source=AddSide(0,"待移动",duplicate.Source);
        var existing=AddSide(1,"已有",duplicate.Existing);
        var panel=new StackPanel { Spacing=12 };
        panel.Children.Add(warning);
        panel.Children.Add(compare);

        var dialog=new ContentDialog
        {
            XamlRoot=XamlRoot,Title="发现重复文件 · "+group.Title,Content=panel,
            PrimaryButtonText="仍移动",SecondaryButtonText="回收待移动文件",CloseButtonText="取消本组",
            DefaultButton=ContentDialogButton.Close
        };
        using var previews=CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var registration=ct.Register(()=>
            DispatcherQueue.TryEnqueue(() => {if (ReferenceEquals(dialog,archiveDuplicateDialog)) dialog.Hide();}));
        archiveDuplicateDialog=dialog;
        try
        {
            var show=dialog.ShowAsync();
            _=ShowDuplicateThumbnailAsync(source,duplicate.Source,previews.Token);
            _=ShowDuplicateThumbnailAsync(existing,duplicate.Existing,previews.Token);
            var result=await show;
            var choice=result switch
            {
                ContentDialogResult.Primary=>ArchiveDuplicateChoice.Move,
                ContentDialogResult.Secondary=>ArchiveDuplicateChoice.Recycle,
                _=>ArchiveDuplicateChoice.Cancel
            };
            if (choice==ArchiveDuplicateChoice.Cancel) VM.Tasks.Cancel(group.Id);
            return choice;
        }
        finally
        {
            previews.Cancel();
            archiveDuplicateDialog=null;
        }

        Image AddSide(int column,string label,string path)
        {
            var image=new Image {Height=100,Stretch=Microsoft.UI.Xaml.Media.Stretch.Uniform};
            var side=new StackPanel {Spacing=5};
            side.Children.Add(Paragraph(label));
            side.Children.Add(image);
            var name=new TextBlock {Text=Path.GetFileName(path),TextTrimming=TextTrimming.CharacterEllipsis,MaxLines=2,TextWrapping=TextWrapping.Wrap};
            ToolTipService.SetToolTip(name,path);
            side.Children.Add(name);
            Grid.SetColumn(side,column);
            compare.Children.Add(side);
            return image;
        }
    }
    private async Task ShowDuplicateThumbnailAsync(Image image,string path,CancellationToken ct)
    {
        try
        {
            var thumbnail=await VM.Images.EnsureThumbnailAsync(new Photo {Path=path},ct);
            if (ct.IsCancellationRequested || thumbnail.Length==0) return;
            var file=await StorageFile.GetFileFromPathAsync(thumbnail);
            using var stream=await file.OpenReadAsync();
            var bitmap=new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            await bitmap.SetSourceAsync(stream);
            if (!ct.IsCancellationRequested) image.Source=bitmap;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { CrashJournal.Fault("Archive.Duplicate.Thumbnail",error); }
    }
    private async void RetryBrandCatalog_Click(object sender,RoutedEventArgs e) => await VM.RetryBrandCatalogWritesAsync(true);
    private Task<ContentDialogResult> DialogAsync(string title,object content,string? primary=null,string? secondary=null,string close="关闭")
        => new ContentDialog { XamlRoot=XamlRoot,Title=title,Content=content,PrimaryButtonText=primary??"",SecondaryButtonText=secondary??"",CloseButtonText=close,DefaultButton=ContentDialogButton.Close }.ShowAsync().AsTask();
    private async void Queue_Click(object sender,RoutedEventArgs e)
    {
        if(VM.Busy) return;
        var list=new ListView { ItemsSource=VM.Groups.Select(g=>g.Title+" · "+g.Subtitle).ToList(),SelectionMode=ListViewSelectionMode.Single,MaxHeight=500,MinWidth=300 };
        if(await DialogAsync("选择照片分组",list,"打开")==ContentDialogResult.Primary && list.SelectedIndex>=0) LocalAction(()=>VM.Selected=VM.Groups[list.SelectedIndex]);
    }
    private void Body_SizeChanged(object sender,SizeChangedEventArgs e)
    {
        var narrow=e.NewSize.Width<920; narrowLayout=narrow;
        QueueColumn.Width=new GridLength(narrow?0:e.NewSize.Width<1150?180:210);
        EditorColumn.Width=new GridLength(narrow?0:e.NewSize.Width<1150?320:350);
        NarrowRow.Height=new GridLength(0); PaneBox.Visibility=narrow?Visibility.Visible:Visibility.Collapsed;
        var compact=e.NewSize.Width<790?Visibility.Collapsed:Visibility.Visible;
        ImportGroupLabel.Visibility=BatchImportLabel.Visibility=ToolboxLabel.Visibility=compact;
        PaneBox.Width=e.NewSize.Width<560?62:80;
        Grid.SetColumn(EditorPane,narrow?1:2); Grid.SetRow(EditorPane,0); Grid.SetColumn(QueuePane,narrow?1:0);
        ApplyPaneVisibility();
        ResizeThumbnails(e.NewSize.Height);UpdateMergeSelection();
        DrawSavedCrop();
    }
    private void Pane_Changed(object sender,SelectionChangedEventArgs e) { if(QueuePane is not null) ApplyPaneVisibility(); }
    private void ApplyPaneVisibility()
    {
        QueuePane.Visibility=!narrowLayout || PaneBox.SelectedIndex==0?Visibility.Visible:Visibility.Collapsed;
        PreviewPane.Visibility=!narrowLayout || PaneBox.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
        EditorPane.Visibility=!narrowLayout || PaneBox.SelectedIndex==2?Visibility.Visible:Visibility.Collapsed;
        if(QueuePane.Visibility==Visibility.Visible) FocusCurrentGroup();
    }
    private Rect ImageRect()
    {
        if(MainImage.Source is not BitmapImage image || image.PixelWidth==0 || image.PixelHeight==0) return new();
        var ratio=Math.Min(PreviewHost.ActualWidth/image.PixelWidth,PreviewHost.ActualHeight/image.PixelHeight);
        var w=image.PixelWidth*ratio; var h=image.PixelHeight*ratio;
        return new((PreviewHost.ActualWidth-w)/2,(PreviewHost.ActualHeight-h)/2,w,h);
    }
    private async void CropToggle_Click(object sender,RoutedEventArgs e) { try { await CaptureVideoFrameAsync();VM.Status=""; }catch(Exception error){VM.Status=error.Message;} }
    private void Crop_Pressed(object sender,PointerRoutedEventArgs e)
    {
        if(CropToggle.IsChecked!=true || currentPhoto is null || displayed?.Editable!=true) return;
        var p=e.GetCurrentPoint(PreviewHost); var rect=ImageRect(); if(!p.Properties.IsLeftButtonPressed || !rect.Contains(p.Position)) return;
        if(rect.Width<=0 || rect.Height<=0 || !PreviewHost.CapturePointer(e.Pointer))return;
        cropStart=p.Position;drawing=true;DrawBox(cropStart,cropStart);e.Handled=true;
    }
    private Point ClampPoint(Point p) { var r=ImageRect(); return new(Math.Clamp(p.X,r.X,r.Right),Math.Clamp(p.Y,r.Y,r.Bottom)); }
    private void Crop_Moved(object sender,PointerRoutedEventArgs e) { if(drawing) DrawBox(cropStart,ClampPoint(e.GetCurrentPoint(PreviewHost).Position)); }
    private void DrawBox(Point a,Point b) { Canvas.SetLeft(CropOutline,Math.Min(a.X,b.X)); Canvas.SetTop(CropOutline,Math.Min(a.Y,b.Y)); CropOutline.Width=Math.Abs(a.X-b.X); CropOutline.Height=Math.Abs(a.Y-b.Y); CropOutline.Visibility=Visibility.Visible; }
    private void Crop_Released(object sender,PointerRoutedEventArgs e)
    {
        if(!drawing || currentPhoto is null) return; drawing=false; var end=ClampPoint(e.GetCurrentPoint(PreviewHost).Position); PreviewHost.ReleasePointerCapture(e.Pointer);
        var r=ImageRect(); if(r.Width<=0 || r.Height<=0 || Math.Abs(end.X-cropStart.X)<8 || Math.Abs(end.Y-cropStart.Y)<8) { DrawSavedCrop(); return; }
        var before=VM.CaptureEdits(displayed is null?[]:new[]{displayed});currentPhoto.Crop=new((Math.Min(cropStart.X,end.X)-r.X)/r.Width,(Math.Min(cropStart.Y,end.Y)-r.Y)/r.Height,Math.Abs(end.X-cropStart.X)/r.Width,Math.Abs(end.Y-cropStart.Y)/r.Height);
        VM.RecordEdits(before,displayed is null?[]:new(){displayed.Id});CrashJournal.Trace("Photo.Crop",displayed?.Id);
        if(displayed is not null) InvalidateEvidence(displayed,"目标框选已改变");
        if(displayed is not null) { VM.MarkTouched(displayed);VM.SaveGroup(displayed);VerificationText.Text="目标已改变，需要重新识别或人工核对。"; } PhotoCaption.Text=currentPhoto.Caption; VM.Status="目标已框选；点击AI识别重新分析。";
    }
    private void Crop_Canceled(object sender,PointerRoutedEventArgs e) { drawing=false; DrawSavedCrop(); }
    private void DrawSavedCrop() {if(drawing || CropOutline is null)return;var r=ImageRect();if(currentPhoto?.Crop is not { } c || r.Width<=0 || r.Height<=0) { CropOutline.Visibility=Visibility.Collapsed; return; } DrawBox(new(r.X+c.X*r.Width,r.Y+c.Y*r.Height),new(r.X+(c.X+c.Width)*r.Width,r.Y+(c.Y+c.Height)*r.Height)); }
    private void ClearCrop_Click(object sender,RoutedEventArgs e) => LocalAction(()=> { if(currentPhoto is not null && displayed?.Editable==true) { currentPhoto.Crop=null; InvalidateEvidence(displayed,"目标框选已改变");VM.MarkTouched(displayed); } });
    private static void InvalidateEvidence(PhotoGroup group,string reason)
    {
        if(group.Suggestion is not null) { group.Suggestion.Conflict=true; group.Suggestion.Uncertainties+="\n"+reason+"，原识别结果仅供参考，需要重新识别或人工核对。"; }
        if(group.Verification is not null) { group.VerificationHistory.Add(group.Verification);group.Verification=null; }
        group.State=reason+" · 请复核";
    }
}
