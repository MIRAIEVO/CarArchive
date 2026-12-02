using Microsoft.UI.Xaml;
using CarArchive.Core;

namespace CarArchive;
public sealed partial class MainPage
{
    private void UndoGroup_Click(object sender,RoutedEventArgs e)=>ApplyGroupHistoryAsync([RequireGroup()],false).Forget(VM);
    private void RedoGroup_Click(object sender,RoutedEventArgs e)=>ApplyGroupHistoryAsync([RequireGroup()],true).Forget(VM);
    private void UndoSelectedGroups_Click(object sender,RoutedEventArgs e)=>ApplyGroupHistoryAsync(SelectedGroups(),false).Forget(VM);
    private void RedoSelectedGroups_Click(object sender,RoutedEventArgs e)=>ApplyGroupHistoryAsync(SelectedGroups(),true).Forget(VM);

    private async Task ApplyGroupHistoryAsync(IReadOnlyList<PhotoGroup> groups,bool redo)
    {
        FlushEditor();
        var edits=groups.ToDictionary(group=>group.Id,group=>VM.EditRecordId(group.Id,redo));
        var handledEdits=new HashSet<string>();
        var done=0;
        var errors=new List<string>();
        foreach(var group in groups)
        {
            var editId=edits[group.Id];
            if(editId is not null && handledEdits.Contains(editId))continue;
            if(!VM.Groups.Contains(group))continue;
            if(group.IsWorking || group.FilesPending){errors.Add("选中的分组有任务尚未完成。");continue;}
            try
            {
                if(!redo && group.Archived)
                {
                    await UndoSelectedMoveAsync(group);
                    if(group.Archived)throw new InvalidOperationException(group.LastError);
                }
                else if(editId is not null)
                {
                    await VM.RestoreEditAsync(group.Id,redo,recordId:editId);
                    handledEdits.Add(editId);
                }
                else if(redo && (await VM.ReadArchiveJobsAsync(group.Id)).FirstOrDefault(job=>job.Direction=="Archive" && job.Status=="Undone") is {} job)
                {
                    await RedoArchiveAsync(job);
                    if(!group.Archived && group.LastError.Length>0)throw new InvalidOperationException(group.LastError);
                    if(!group.Archived)continue;
                }
                else continue;
                done++;
            }
            catch(Exception error){errors.Add(error.Message);}
        }
        if(!categoryClosed)RenderSelection();
        var action=redo?"重做":"撤回";
        VM.Status=done>0?$"已{action} {done} 项操作。":$"没有可{action}的所选分组操作。";
        if(errors.Count>0) VM.Status+=" "+errors[0];
    }

    private async Task RedoArchiveAsync(ArchiveJob original)
    {
        var group=VM.Groups.First(g=>g.Id==original.GroupId);
        if(!group.Editable)throw new InvalidOperationException("本组当前不可重做归档。");
        var folderDirectory=Path.GetDirectoryName(original.Entries[0].Destination)!;
        var brandDirectory=Path.GetDirectoryName(folderDirectory)!;
        var root=Path.GetDirectoryName(brandDirectory)!;
        var folder=Path.GetFileName(folderDirectory);var brand=Path.GetFileName(brandDirectory);
        if(!await ConfirmAsync("archive","重做原归档",Paragraph("按原路径归档到："+folderDirectory),"确认并移动","取消"))return;
        group.FolderName=folder;group.TargetBrand=brand;VM.SaveGroup(group);
        await VM.RunGroupAsync(group,"归档",true,ct=>VM.ArchiveAsync(group,ct,root,brand,folder,
            (duplicate,token)=>ConfirmArchiveDuplicateAsync(group,duplicate,token),autoAdvance:false));
    }
}
