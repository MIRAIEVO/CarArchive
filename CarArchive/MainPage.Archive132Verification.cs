#if DEBUG
using CarArchive.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;

namespace CarArchive;

public sealed partial class MainPage
{
    private async Task VerifyArchive132Async(string directory)
    {
        try
        {
            var source=await FixtureImageAsync(Path.Combine(directory,"source.jpg"),800,600);
            await VM.ImportAsync([source],true,default);
            await VM.BackgroundImport;
            var group=VM.Selected!;
            var root=Path.Combine(directory,"library");
            var target=Directory.CreateDirectory(Path.Combine(root,"BMW","M3")).FullName;
            var existing=Path.Combine(target,"renamed.jpg");
            File.Copy(source,existing);
            VM.State.Settings.ArchiveRoot=root;group.TargetBrand="BMW";group.FolderName="M3";RenderSelection();
            if(!OpenBrandButton.IsEnabled || !OpenModelButton.IsEnabled || ModelDirectoryPath()!=target || YearsEdit.Header?.ToString()!="生产年份" || WorldwideLimitEdit.Header?.ToString()!="限量")throw new Exception("Brand action or years label");
            foreach (var button in new[]{ChooseArchiveRootButton,OpenBrandButton,OpenModelButton})
                if (button.Width!=34 || button.Height!=34 || !button.CornerRadius.Equals(new CornerRadius(7)))
                    throw new Exception("Archive directory buttons should share the rounded square style");
            var otherSource=await FixtureImageAsync(Path.Combine(directory,"other.jpg"),640,480);
            await VM.ImportAsync([otherSource],true,default);await VM.BackgroundImport;
            var other=VM.Selected!;
            VM.Selected=group;RenderSelection();
            var task=ArchiveCoreAsync();
            var dialog=await WaitForDuplicateDialogAsync();
            var images=VisualDescendants((UIElement)dialog.Content).OfType<Image>().ToArray();
            for (var i=0;i<120 && images.Any(image=>image.Source is null);i++) await Task.Delay(25);
            if (images.Length!=2 || images.Any(image=>image.Source is null)) throw new Exception("Missing duplicate thumbnails");
            var close=VisualDescendants(dialog).OfType<Button>().First(button=>button.Content?.ToString()=="取消本组");
            ((IInvokeProvider)new ButtonAutomationPeer(close).GetPattern(PatternInterface.Invoke)).Invoke();
            await task;
            if(!File.Exists(source)||!File.Exists(existing)||group.Archived)throw new Exception("Cancel changed files");
            var recycleChoice=ConfirmArchiveDuplicateAsync(group,new ArchiveDuplicate(source,existing,""),default);
            var queued=ConfirmArchiveDuplicateAsync(other,new ArchiveDuplicate(otherSource,existing,""),default);
            dialog=await WaitForDuplicateDialogAsync();
            var recycle=VisualDescendants(dialog).OfType<Button>().First(button=>Equals(button.Content,"回收待移动文件"));
            ((IInvokeProvider)new ButtonAutomationPeer(recycle).GetPattern(PatternInterface.Invoke)).Invoke();
            if(await recycleChoice!=ArchiveDuplicateChoice.Recycle)throw new Exception("Duplicate recycle decision did not reach the archive planner");
            dialog=await WaitForDuplicateDialogAsync();
            close=VisualDescendants(dialog).OfType<Button>().First(button=>Equals(button.Content,"取消本组"));
            ((IInvokeProvider)new ButtonAutomationPeer(close).GetPattern(PatternInterface.Invoke)).Invoke();
            if(await queued!=ArchiveDuplicateChoice.Cancel)throw new Exception("The next duplicate did not wait for the first dialog");
            VM.Selected=group;RenderSelection();
            var moving=ArchiveCoreAsync();
            dialog=await WaitForDuplicateDialogAsync();
            var move=VisualDescendants(dialog).OfType<Button>().First(button=>button.Content?.ToString()=="仍移动");
            ((IInvokeProvider)new ButtonAutomationPeer(move).GetPattern(PatternInterface.Invoke)).Invoke();
            await moving;
            if(File.Exists(source)||!File.Exists(existing)||!group.Archived||VM.Selected!=other)
                throw new Exception($"Archive or selection failed: source={File.Exists(source)}, comparison={File.Exists(existing)}, archived={group.Archived}, selected={VM.Selected?.Title}");
            VM.Selected=group;RenderSelection();
            if(!OpenBrandButton.IsEnabled)throw new Exception("Archived directory action disabled");
            if (File.Exists(BrandWorkbook.SourcePath(Path.Combine(root,"BMW")))) throw new Exception("Archiving into an existing directory should not create a workbook");
            await VerifyArchiveConcurrencyAsync(directory,root,group,other);
            await VerifyArchiveMergeAsync(directory,root,group,other);
            await VerifyGroupHistoryRetentionAsync(directory);
            File.WriteAllText(Path.Combine(directory,"result.txt"),"Passed");
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"result.txt"),error.ToString());}
    }

    private async Task<ContentDialog> WaitForDuplicateDialogAsync()
    {
        for (var attempt=0;attempt<150;attempt++)
        {
            if (archiveDuplicateDialog is {} dialog && ModalOpen() &&
                VisualDescendants(dialog).OfType<Button>().Any(button=>Equals(button.Content,"仍移动")))
                return dialog;
            await Task.Delay(25);
        }
        throw new Exception("Expected a native duplicate dialog");
    }

    private async Task VerifyGroupHistoryRetentionAsync(string fixture)
    {
        var path=await FixtureImageAsync(Path.Combine(fixture,"history.jpg"),456,322);
        await VM.ImportAsync([path],true,default);
        await VM.BackgroundImport;
        var group=RequireGroup();
        VM.Store.SaveJob(new ArchiveJob { GroupId=group.Id,Status="RedoDiscarded" });
        for (var i=0;i<13;i++)
        {
            var before=VM.CaptureEdits([group]);
            group.FolderName=$"Model {i}";
            group.Confirmed.Series=$"Series {i}";
            VM.RecordEdits(before,new() {group.Id});
        }
        var historyPath=Path.Combine(ViewModels.MainViewModel.DataDirectory,"edit-history.json");
        List<ViewModels.MainViewModel.EditRecord> ReadHistory() =>
            System.Text.Json.JsonSerializer.Deserialize<List<ViewModels.MainViewModel.EditRecord>>(File.ReadAllText(historyPath),StateStore.Json)!;
        var count=-1;
        for (var attempt=0;attempt<60;attempt++)
        {
            await Task.Delay(50);await VM.FlushWritesAsync();
            count=ReadHistory().Count(edit=>edit.After.ContainsKey(group.Id));
            if (count==10 && (await VM.ReadArchiveJobsAsync(group.Id)).Count==0) break;
        }
        if (count!=10 || (await VM.ReadArchiveJobsAsync(group.Id)).Count!=0) throw new Exception("The group operation limit was not applied");
        VM.RemoveGroups([group]);await VM.FlushWritesAsync();
        if (ReadHistory().Any(edit=>edit.Before.ContainsKey(group.Id) || edit.After.ContainsKey(group.Id)) || !File.Exists(path))
            throw new Exception("Removing a group did not clear its history or preserve its source");
    }

    private async Task VerifyArchiveConcurrencyAsync(string directory,string root,PhotoGroup archived,PhotoGroup other)
    {
        await UndoSelectedMoveAsync(archived);
        if(archived.Archived)throw new Exception("Initial undo did not restore the group");
        archived.FolderName="Unique first";
        archived.Confirmed=new() {Brand="BMW",Series="M3",Code="G80",Phase="LCI",ProductionYears="2024-2026",WorldwideLimit="125"};
        other.FolderName="Unique second";
        other.TargetBrand="BMW";
        var spareSource=await FixtureImageAsync(Path.Combine(directory,"third.jpg"),320,240);
        await VM.ImportAsync([spareSource],true,default);await VM.BackgroundImport;
        var spare=VM.Selected!;
        spare.TargetBrand="BMW";spare.FolderName="Untouched";
        VM.State.Settings.AutoAdvanceAfterArchive=false;
        VM.Selected=archived;RenderSelection();

        async Task InvokeMenuAsync(MenuFlyoutItem item)
        {
            ((MenuFlyout)GroupList.ContextFlyout).ShowAt(GroupList);
            await Task.Delay(140);
            if(!item.IsEnabled)throw new Exception("Group context command disabled: "+item.Name);
            ((IInvokeProvider)new MenuFlyoutItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)).Invoke();
        }
        async Task UntilAsync(Func<bool> condition)
        {
            for(var attempt=0;attempt<240 && !condition();attempt++)await Task.Delay(25);
            if(!condition())throw new TimeoutException("Timed out waiting for the group operation: "+VM.Status);
        }
        async Task TestFileWorkAsync(Func<Task> start,Action whileMoving)
        {
            var uiThread=Environment.CurrentManagedThreadId;
            var started=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release=new ManualResetEventSlim();
            VM.Archive.DiagnosticTrace=message=>
            {
                if(message.StartsWith("Journal Done ",StringComparison.Ordinal) && started.TrySetResult(Environment.CurrentManagedThreadId))
                    release.Wait(TimeSpan.FromSeconds(10));
            };
            Task? operation=null;
            try
            {
                operation=start();
                if(await started.Task.WaitAsync(TimeSpan.FromSeconds(8))==uiThread)throw new Exception("File operation ran on the dispatcher");
                whileMoving();
            }
            finally
            {
                release.Set();
                if(operation is not null)await operation;
                VM.Archive.DiagnosticTrace=null;
            }
        }
        await TestFileWorkAsync(ArchiveCoreAsync,()=>
        {
            if(!GroupList.IsEnabled || !archived.IsWorking)throw new Exception("Archive disabled the group list");
            GroupList.SelectedItem=spare;
            if(VM.Selected!=spare)throw new Exception("Selection did not change during a file write");
            PasteIdentity_Click(PasteIdentityButton,new RoutedEventArgs());
            if (!pasteIdentityOpen || pasteIdentityFlyout is null) throw new Exception("Paste JSON did not open while another group was moving");
            pasteIdentityFlyout.Hide();
            GroupList.SelectedItem=archived;
        });
        if(!archived.Archived || VM.Selected!=archived)throw new Exception("Auto-advance switch did not retain selection");
        var metadata=BrandWorkbook.Read(BrandWorkbook.SourcePath(Path.Combine(root,"BMW"))).Rows.Single(row=>row.Folder=="Unique first");
        if (metadata.Code!="G80" || metadata.Phase!="LCI" || metadata.Years!="2024-2026" || metadata.WorldwideLimit!="125")
            throw new Exception("New archive did not write the confirmed fields");
        await TestFileWorkAsync(()=>UndoSelectedMoveAsync(archived),()=>
        {
            GroupList.SelectedItem=spare;
            if(VM.Selected!=spare)throw new Exception("Selection did not change during reverse file work");
        });
        if(archived.Archived || VM.Selected!=spare || Directory.Exists(Path.Combine(root,"BMW","Unique first")))
            throw new Exception("Reversal did not preserve selection or remove its empty folder");

        VM.Selected=archived;RenderSelection();
        GroupList.SelectedItems.Add(other);
        if(SelectedGroups().Length!=2)throw new Exception("Fixture could not multiselect two groups");
        other.TargetBrand="";
        UpdateGroupContextAvailability(SelectedGroups());
        if(ArchiveGroupsMenu.IsEnabled)throw new Exception("Archive enabled with a missing brand");
        other.TargetBrand="BMW";
        await InvokeMenuAsync(ArchiveGroupsMenu);
        await UntilAsync(()=>archived.Archived && other.Archived && !archived.IsWorking && !other.IsWorking);
        if(spare.Archived || !File.Exists(spareSource) || !Directory.Exists(Path.Combine(root,"BMW","Unique second")))
            throw new Exception("Batch archive ignored the selection");
        await InvokeMenuAsync(UndoSelectedGroupsMenu);
        await UntilAsync(()=>!archived.Archived && !other.Archived && !archived.IsWorking && !other.IsWorking);
        if(!File.Exists(archived.Photos[0].Path) || !File.Exists(other.Photos[0].Path))
            throw new Exception("Batch undo failed to restore both files");
        VM.State.Settings.AutoAdvanceAfterArchive=true;
        GroupList.SelectedItem=archived;
        VM.Selected=archived;RenderSelection();
        await ArchiveCoreAsync();
        if(!archived.Archived || VM.Selected!=other)throw new Exception("Enabled auto-advance did not choose the next pending group");
        await VerifyArchiveCompletionLoadAsync(directory,root,archived,other,spare);
    }

    private async Task VerifyArchiveMergeAsync(string fixture,string root,PhotoGroup archived,PhotoGroup extraArchived)
    {
        var file=await FixtureImageAsync(Path.Combine(fixture,"merge-incoming.jpg"),711,533);
        await VM.ImportAsync([file],true,default);
        await VM.BackgroundImport;
        var pending=VM.Selected!;
        var otherRoot=Path.Combine(fixture,"changed-archive-root");
        VM.State.Settings.ArchiveRoot=otherRoot;
        pending.TargetBrand="Other brand";
        pending.FolderName="Other model";
        RenderSelection();
        GroupList.SelectedItems.Add(archived);
        GroupList.SelectedItems.Add(extraArchived);
        UpdateMergeSelection();
        if(SelectedGroups().Length!=3 || MergeSelectionButton.Visibility!=Visibility.Collapsed)
            throw new Exception("Mixed merge allowed more than two groups");
        GroupList.SelectedItems.Remove(extraArchived);
        UpdateMergeSelection();
        UpdateGroupContextAvailability(SelectedGroups());
        if(SelectedGroups().Length!=2 || MergeSelectionButton.Visibility!=Visibility.Visible || !MergeGroupsMenu.IsEnabled)
            throw new Exception("One archived group and one pending group must show the merge action");

        ((IInvokeProvider)new ButtonAutomationPeer(MergeSelectionButton).GetPattern(PatternInterface.Invoke)).Invoke();
        for(var attempt=0;attempt<280 && (mergingGroups || !pending.Archived);attempt++)await Task.Delay(25);
        var expected=Path.Combine(root,"BMW","Unique first",Path.GetFileName(file));
        if(!pending.Archived || !archived.Archived || File.Exists(file) || !File.Exists(expected) ||
            !File.Exists(archived.Photos[0].Path) || Directory.Exists(otherRoot) || pending.TargetBrand!="BMW" || pending.FolderName!="Unique first")
            throw new Exception("Mixed merge missed the logged target directory: "+pending.LastError);
        File.WriteAllText(Path.Combine(fixture,"mixed-archive.txt"),"Passed: exactly two groups; original journal directory; selected source moved; original archived file intact.");
    }

    private async Task VerifyArchiveCompletionLoadAsync(string directory,string root,PhotoGroup archived,PhotoGroup other,PhotoGroup last)
    {
        await Task.Run(()=>
        {
            for(var index=0;index<1200;index++)
                Directory.CreateDirectory(Path.Combine(root,$"Fixture {index/20}",$"Model {index} (1st)"));
        });
        var fixture=await Task.Run(()=>
        {
            var samples=new List<NamingLearningSample>();
            var rules=new List<LocalNamingRule>();
            for(var index=0;index<1800;index++)
            {
                var car=new CarIdentity {Brand="Fixture",Series=$"Series {index}",Variant=$"Series {index} Touring",Generation="1st"};
                var sample=new NamingLearningSample {Identity=car,GeneratedName=car.Variant,FinalName=car.Variant};
                samples.Add(sample);
                rules.Add(new() {Brand=car.Brand,Kind="Exact",IdentityKey=car.NamingKey,To=car.Variant,SourceBacked=true,SampleIds=[sample.Id]});
            }
            return (Samples:samples,Rules:rules);
        });
        var unarchived=await FixtureImageAsync(Path.Combine(directory,"editable-during-maintenance.jpg"),410,310);
        await VM.ImportAsync([unarchived],true,default);
        await VM.BackgroundImport;
        VM.State.NamingSamples=fixture.Samples;
        VM.State.LocalNamingRules=fixture.Rules;
        VM.SaveHeader();
        other.Confirmed=new(){Brand="BMW",Series="X1",Variant="X1",Generation="1st"};
        last.Confirmed=new(){Brand="BMW",Series="X2",Variant="X2",Generation="2nd"};
        VM.Selected=last;RenderSelection();
        await VM.PrepareNamingGuideAsync();
        var previousGuide=VM.Naming.Guide;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        var previous=clock.Elapsed;
        var longest=TimeSpan.Zero;
        var timer=DispatcherQueue.CreateTimer();timer.Interval=TimeSpan.FromMilliseconds(20);
        timer.Tick+=(_,_)=>{var now=clock.Elapsed;var gap=now-previous;if(gap>longest)longest=gap;previous=now;};
        timer.Start();
        var selections=0;
        try
        {
            await ArchiveGroupsAsync([other,last]);
            while(clock.Elapsed<TimeSpan.FromSeconds(25))
            {
                if(ModalOpen())throw new Exception("Final archive presented a modal window");
                var next=selections%2==0?archived:other;
                GroupList.SelectedItem=next;
                if(VM.Selected!=next)throw new Exception("Final archive maintenance blocked group selection");
                selections++;
                if(selections==1)
                {
                    var editable=VM.Groups.First(candidate=>candidate.Editable);
                    GroupList.SelectedItem=editable;
                    PasteIdentity_Click(PasteIdentityButton,new RoutedEventArgs());
                    if (!pasteIdentityOpen) throw new Exception("Paste JSON did not open during archive maintenance");
                    pasteIdentityFlyout?.Hide();
                }
                if(selections>10 && VM.Naming.Guide!=previousGuide && VM.State.NamingSamples.Any(sample=>sample.Identity.Series=="X2"))break;
                await Task.Delay(35);
            }
        }
        finally {timer.Stop();}
        if(!other.Archived || !last.Archived || VM.Naming.Guide==previousGuide ||
            !VM.State.NamingSamples.Any(sample=>sample.Identity.Series=="X2"))throw new Exception("Archive maintenance did not complete");
        File.WriteAllText(Path.Combine(directory,"completion-responsiveness.txt"),$"{selections} selection changes; longest UI timer interval {longest.TotalMilliseconds:F0} ms");
        if(longest>TimeSpan.FromMilliseconds(600))throw new Exception($"Archive maintenance stalled the UI timer for {longest.TotalMilliseconds:F0} ms");
    }
}
#endif
