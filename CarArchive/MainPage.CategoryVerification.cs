#if DEBUG
using System.Text.Json;
using CarArchive.Core;
using Microsoft.UI.Xaml;
using Windows.System;

namespace CarArchive;

public sealed partial class MainPage
{
    private async Task RunCategoryVerificationAsync(string directory)
    {
        directory=Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);
        var reportPath=Path.Combine(directory,"category-verification.json");
        try
        {
            if(!Path.GetFullPath(ViewModels.MainViewModel.DataDirectory).StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) || VM.Groups.Count>0)
                throw new InvalidOperationException("Category verification needs a new isolated data directory.");
            var root=Path.Combine(directory,"library");
            foreach(var path in new[] { "Audi/A4 Avant (B9 Facelift)","Audi/A4 Sedan (B9)","Benz/S-Class (W223)","Other/A4 Avant (B9 Facelift)" })
                Directory.CreateDirectory(Path.Combine(root,path.Replace('/',Path.DirectorySeparatorChar)));
            var alternateRoot=Path.Combine(directory,"alternate");Directory.CreateDirectory(Path.Combine(alternateRoot,"Honda","Civic (FK8)"));
            var source=Path.Combine(directory,"source.jpg");await File.WriteAllBytesAsync(source,await Services.PhotoService.ConnectivityImageAsync());
            await VM.ImportAsync([source],true,default);await VM.BackgroundImport;
            var first=VM.Groups[0];var second=await VM.DuplicateAsync(first,default);
            first.Confirmed=new() { Brand="Audi",Series="A4",Code="B9" };first.FolderName="Original manual name";first.TargetBrand="Audi";first.ManualName=false;
            second.FolderName="Second independent group";second.TargetBrand="Audi";
            VM.State.Settings.ArchiveRoot=root;
            VM.State.Names.Add(new("fixture-benz","Mercedes-Benz","E-Class (W214)"));
            VM.State.Names.Add(new("fixture-audi","Audi","a4 avant (b9 facelift)"));
            VM.State.BrandFolders["Mercedes-Benz"]="Benz";
            VM.Selected=first;RenderSelection();await RefreshCategoryCatalogAsync();
            if(categoryItems.Count!=4 || categoryItems.Any(item=>!item.Exists) || first.ManualName) throw new Exception("Disk-only catalog or programmatic-load guard failed.");
            FolderEdit.Text="A4 avnat B9";FolderEdit.Focus(FocusState.Programmatic);OpenFolderSuggestions();await categoryRefresh;await Task.Delay(150);
            var matches=SuggestionItems(FolderEdit).ToArray();
            if(!SuggestionOpen(FolderEdit) || matches.Length==0 || matches[0].FolderName!="A4 Avant (B9 Facelift)" || matches[0].BrandDirectory!="Audi")
                throw new Exception("Focus-triggered fuzzy suggestions did not open or rank correctly.");
            if(first.ManualName || first.FolderName!="Original manual name" || matches.Any(item=>item.DisplayName!=item.FolderName+" / "+item.BrandDirectory))
                throw new Exception("Opening suggestions modified the group or changed the compact model/brand presentation.");
            CloseFolderSuggestions();OpenFolderSuggestions();await categoryRefresh;
            // A cache hit no longer waits for a disk rescan. Wait for the native Closed callback.
            for(int frame=0;frame<40 && !SuggestionOpen(FolderEdit);frame++)await Task.Delay(16);
            if(!SuggestionOpen(FolderEdit)) throw new Exception("Reopening suggestions without editing input failed.");
            suggestionsList!.SelectedIndex=0;
            CommitFolderText();
            if(first.FolderName!="A4 avnat B9" || !first.ManualName || SuggestionOpen(FolderEdit))
                throw new Exception("Enter replaced typed text with the highlighted match.");
            CloseFolderSuggestions();RenderSelection();
            var chosen=categoryItems.First(item=>item.BrandDirectory=="Benz" && item.Exists);
            suggestionsGroupId=first.Id;ChooseCategory(chosen);
            if(first.TargetBrand!="Benz" || first.FolderName!="S-Class (W223)" || first.Confirmed.Brand!="Audi" || !first.ManualName) throw new Exception("Endpoint synchronization failed.");
            VM.Selected=second;RenderSelection();ChooseCategory(chosen);
            if(second.FolderName!="Second independent group") throw new Exception("Stale suggestions crossed groups.");
            VM.State.Settings.ArchiveRoot=alternateRoot;RenderSelection();await RefreshCategoryCatalogAsync();
            if(categoryItems.Any(item=>item.FolderName=="A4 Sedan (B9)") || categoryItems.All(item=>item.FolderName!="Civic (FK8)")) throw new Exception("Root change retained stale disk endpoints.");
            first.FolderName="Original manual name";first.TargetBrand="Audi";first.ManualName=false;
            VM.State.Settings.ArchiveRoot=root;VM.Selected=first;RenderSelection();await RefreshCategoryCatalogAsync();VM.Save();await VM.FlushWritesAsync();
            await Task.Delay(500);
            if(first.ManualName) throw new Exception("Delayed text events marked a programmatic render as a manual edit.");
            var extra=new List<PhotoGroup>();
            for(int i=0;i<5;i++)
            {
                var group=new PhotoGroup();
                group.Photos.Add(new Photo { Path=source,OriginalPath=source });
                VM.Groups.Add(group);extra.Add(group);
            }
            var index=VM.Groups.IndexOf(first);
            var targets=VM.Groups.Skip(index+1).Take(5).Select(g=>g.Photos[0].Id).ToArray();
            for(int i=0;i<100 && !targets.All(readyPreviews.ContainsKey);i++)await Task.Delay(30);
            if(targets.Length!=5 || !targets.All(readyPreviews.ContainsKey))
                throw new Exception("Nearby preview scheduling failed");
            var warmed=VM.Groups[index+1];
            VM.Selected=warmed;RenderSelection();
            for(int i=0;i<100 && !ReferenceEquals(MainImage.Source, readyPreviews[warmed.Photos[0].Id].Image);i++)await Task.Delay(30);
            if(!ReferenceEquals(MainImage.Source, readyPreviews[warmed.Photos[0].Id].Image))throw new Exception("Preloaded original not displayed");
            VM.Selected=first;RenderSelection();
            foreach(var group in extra)VM.Groups.Remove(group);
            await Task.Delay(150);
            if(extra.Any(g=>readyPreviews.ContainsKey(g.Photos[0].Id) || HasFrame(g.Photos[0])))throw new Exception("Removed original retained");
            VM.Status="自动补全验证环境 · 仅使用合成图片，不联网。";
            AddShortcut(VirtualKey.L,VirtualKeyModifiers.Control|VirtualKeyModifiers.Shift,(_,_)=>RequestedTheme=ElementTheme.Light);
            AddShortcut(VirtualKey.D,VirtualKeyModifiers.Control|VirtualKeyModifiers.Shift,(_,_)=>RequestedTheme=ElementTheme.Dark);
            AddShortcut(VirtualKey.N,VirtualKeyModifiers.Control|VirtualKeyModifiers.Shift,(_,_)=> { App.MainWindow!.AppWindow.Resize(new(850,900));PaneBox.SelectedIndex=2; });
            AddShortcut(VirtualKey.W,VirtualKeyModifiers.Control|VirtualKeyModifiers.Shift,(_,_)=>App.MainWindow!.AppWindow.Resize(new(1400,950)));
            var timer=DispatcherQueue.CreateTimer();timer.Interval=TimeSpan.FromMilliseconds(250);string previous="";
            timer.Tick+=(_,_)=>
            {
                var snapshot=JsonSerializer.Serialize(new { Status="Passed",PreflightChecks=11,Root=VM.State.Settings.ArchiveRoot,Selected=displayed?.Id,
                    Input=FolderEdit.Text,Brand=TargetBrandEdit.Text,Target=TargetPathText.Text,Open=SuggestionOpen(FolderEdit),
                    Suggestions=SuggestionItems(FolderEdit).Select(item=>new { item.FolderName,item.BrandDirectory,item.Exists }).ToArray(),
                    Groups=VM.Groups.Select(group=>new { group.Id,group.FolderName,group.TargetBrand,group.ManualName,IdentityBrand=group.Confirmed.Brand }).ToArray(),
                    FooterBottom=ArchiveFooter.TransformToVisual(BodyGrid).TransformPoint(new(0,ArchiveFooter.ActualHeight)).Y,BodyHeight=BodyGrid.ActualHeight,
                    Theme=ActualTheme.ToString(),Narrow=narrowLayout,SourceExists=File.Exists(source),Jobs=VM.Store.Jobs().Count },StateStore.Json);
                if(snapshot!=previous) { File.WriteAllText(reportPath,snapshot);previous=snapshot; }
            };
            timer.Start();App.MainWindow!.Closed+=(_,_)=>timer.Stop();
        }
        catch(Exception error) { File.WriteAllText(reportPath,JsonSerializer.Serialize(new { Status="Failed",Error=error.ToString() },StateStore.Json));VM.Status="自动补全验证失败："+error.Message; }
    }
}
#endif
