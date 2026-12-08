using System.Text.Json;
using CarArchive.Core;
namespace CarArchive.ViewModels;
public sealed partial class MainViewModel
{
    public sealed class EditRecord
    {
        public string Id {get;set;}=Guid.NewGuid().ToString("N");
        public Dictionary<string,string> Before {get;set;}=[];
        public Dictionary<string,string> After {get;set;}=[];
        public Dictionary<string,int> Positions {get;set;}=[];
        public Dictionary<string,string> Backups {get;set;}=[];
        public Dictionary<string,string> Hashes {get;set;}=[];
        public bool Recycle {get;set;}
        public string PhotoOperationId {get;set;}="";
        public string Kind {get;set;}="Edit";
        public bool Undone {get;set;}
        public string Phase {get;set;}="Ready";
        public long Sequence {get;set;}=DateTime.UtcNow.Ticks;
        public EditRecord Snapshot()
        {
            var copy=(EditRecord)MemberwiseClone();
            copy.Backups=new(Backups);
            copy.Hashes=new(Hashes);
            return copy;
        }
    }
    private List<EditRecord>? editRecords;
    private string HistoryPath=>Path.Combine(DataDirectory,"edit-history.json");
    private List<EditRecord> History=>editRecords??=File.Exists(HistoryPath)?JsonSerializer.Deserialize<List<EditRecord>>(File.ReadAllText(HistoryPath),StateStore.Json)??[]:[];
    private void SaveHistory()
    {
        var snapshot=History.Select(record=>record.Snapshot()).ToArray();
        Enqueue(()=>NamingGuideStore.WriteAtomic(HistoryPath,JsonSerializer.Serialize(snapshot,StateStore.Json),false));
    }
    public Dictionary<string,string> CaptureEdits(IEnumerable<PhotoGroup>? groups=null)=>(groups??Groups).ToDictionary(g=>g.Id,g=>JsonSerializer.Serialize(g,StateStore.Json));
    public void RecordEdits(Dictionary<string,string> before,HashSet<string>? scope=null,bool coalesce=false)
    {
        var after=CaptureEdits(scope is null?null:Groups.Where(g=>scope.Contains(g.Id)));var changed=before.Keys.Union(after.Keys).Where(id=>before.GetValueOrDefault(id)!=after.GetValueOrDefault(id)).ToHashSet();
        // Never restore groups which were running during the edit.
        changed.RemoveWhere(id=>Groups.FirstOrDefault(g=>g.Id==id)?.IsWorking==true || scope is not null && !scope.Contains(id));
        if(changed.Count==0) return;
        Enqueue(()=>
        {
            foreach(var id in changed)
                foreach(var job in Database.JobsForGroup(id).Where(j=>j.Status=="Undone"))
                {job.Status="RedoDiscarded";Database.SaveJob(job);}
        });
        DiscardEditRecords(History.Where(r=>r.Undone && r.Phase=="Ready" && r.Before.Keys.Union(r.After.Keys).Any(changed.Contains)).ToArray());
        var record=new EditRecord { Before=before.Where(x=>changed.Contains(x.Key)).ToDictionary(),After=after.Where(x=>changed.Contains(x.Key)).ToDictionary(),Positions=Groups.Select((g,i)=>(g.Id,i)).Where(x=>changed.Contains(x.Id)).ToDictionary(x=>x.Id,x=>x.i) };
        var previous=History.LastOrDefault();
        if(coalesce && previous is {Undone:false,Kind:"Fields"} && record.Sequence-previous.Sequence<TimeSpan.FromSeconds(2).Ticks && previous.After.Keys.Order().SequenceEqual(record.After.Keys.Order())) {previous.After=record.After;previous.Sequence=record.Sequence;}
        else {record.Kind=coalesce?"Fields":"Edit";History.Add(record);}SaveHistory();
        ScheduleHistoryRetention(changed.ToArray());
    }
    public string? EditRecordId(string groupId,bool redo)=>FindEdit(groupId,redo)?.Id;
    public async Task RestoreEditAsync(string? groupId,bool redo,CancellationToken ct=default,string? recordId=null)
    {
        var record=(recordId is null?FindEdit(groupId,redo):History.FirstOrDefault(r=>r.Id==recordId && r.Undone==redo))
            ?? throw new InvalidOperationException("没有可撤回或重做的编辑。");
        var ids=record.Before.Keys.Union(record.After.Keys).ToHashSet();
        var groups=Groups.Where(g=>ids.Contains(g.Id)).ToArray();
        if(groups.Any(g=>g.IsWorking || g.FilesPending)) throw new InvalidOperationException("关联分组正在执行任务。");
        // File changes are serialized with archive/copy/recycle. The restore rechecks group state.
        var targets=groups.Length>0?groups:new[]{new PhotoGroup()};
        await Tasks.RunManyAsync(targets,"撤回编辑",true,token=>RestoreEditCoreAsync(record,groupId,redo,token),_=>{},ct);
        if(targets.Any(g=>g.TaskState==GroupTaskState.Failed)) throw new IOException(targets.First(g=>g.TaskState==GroupTaskState.Failed).LastError);
    }
    private EditRecord? FindEdit(string? groupId,bool redo)=>History.Where(r=>r.Undone==redo && (groupId is null || r.Before.ContainsKey(groupId)||r.After.ContainsKey(groupId))).OrderByDescending(r=>r.Sequence).FirstOrDefault();
    public long LatestRedoTicks=>FindEdit(null,true)?.Sequence??0;
    public long LatestEditTicks=>FindEdit(null,false)?.Sequence??0;
    public bool CanEditHistory(string? groupId,bool redo)=>FindEdit(groupId,redo) is not null;
    private async Task RestoreEditCoreAsync(EditRecord record,string? groupId,bool redo,CancellationToken ct)
    {
        if(record.Undone!=redo || !History.Contains(record))throw new InvalidOperationException("该操作的撤回状态已改变。");
        var ids=record.Before.Keys.Union(record.After.Keys).ToHashSet();
        if(Groups.Any(g=>ids.Contains(g.Id) && (g.IsWorking && g.TaskKind!="撤回编辑"||g.Archived||g.FilesPending))) throw new InvalidOperationException("请先完成任务或撤销归档，再撤回编辑。");
        if(History.Any(r=>r!=record && r.Sequence>record.Sequence && !r.Undone && r.Before.Keys.Union(r.After.Keys).Any(ids.Contains))) throw new InvalidOperationException("请先撤回此组后续关联操作。");
        var target=redo?record.After:record.Before;
        var restored=target.Values.Select(s=>JsonSerializer.Deserialize<PhotoGroup>(s,StateStore.Json)!).ToList();
        record.Phase=redo?"Redoing":"Undoing";SaveHistory();await FlushWritesAsync();
        // Only app-owned independent copies can be moved into undo storage.
        var managed=Path.GetFullPath(Path.Combine(DataDirectory,"managedphotos"))+Path.DirectorySeparatorChar;
        if(record.Recycle)
        {
            if(!redo)
            {
                var files=record.Backups.ToArray();
                var hashes=new Dictionary<string,string>(record.Hashes);
                await Task.Run(async()=>
                {
                    foreach(var file in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        if(!hashes.TryGetValue(file.Key,out var expected)||!File.Exists(file.Value)||await ArchiveService.HashAsync(file.Value,ct)!=expected) throw new IOException("源照片撤回备份缺失或发生变化。");
                        if(File.Exists(file.Key)&&await ArchiveService.HashAsync(file.Key,ct)!=expected) throw new IOException("原位置已有不同文件，未覆盖："+file.Key);
                    }
                    foreach(var file in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        if(!File.Exists(file.Key)){Directory.CreateDirectory(Path.GetDirectoryName(file.Key)!);File.Copy(file.Value,file.Key,false);}
                    }
                },ct);
            }
            else foreach(var g in Groups.Where(g=>ids.Contains(g.Id)).ToList())
            {
                var photos=g.Photos.Where(p=>record.Backups.ContainsKey(p.Path)).ToList();if(photos.Count==0)continue;
                var state=new WorkspaceState{Groups=Groups.ToList()};
                var operation=await Task.Run(()=>PhotoLifecycle.PlanRecycleAsync(g,photos,state,ct),ct);await ExecuteRecycleAsync(g,operation,ct);
            }
        }
        else if(!redo)
        {
            var remaining=Groups.Where(g=>!ids.Contains(g.Id)).SelectMany(g=>g.Photos).Concat(restored.SelectMany(g=>g.Photos)).Select(p=>p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var candidates=Groups.Where(g=>ids.Contains(g.Id)).SelectMany(g=>g.Photos).Select(p=>p.Path).Distinct(StringComparer.OrdinalIgnoreCase).Where(path=>path.StartsWith(managed,StringComparison.OrdinalIgnoreCase)&&!remaining.Contains(path)).ToArray();
            var files=await Task.Run(()=>candidates.Where(File.Exists).ToArray(),ct);
            foreach(var path in files)
            {
                ct.ThrowIfCancellationRequested();var backup=Path.Combine(DataDirectory,"undo",record.Id,Guid.NewGuid().ToString("N"),Path.GetFileName(path));
                record.Backups[path]=backup;record.Hashes[path]=await Task.Run(()=>ArchiveService.HashAsync(path,ct),ct);
                SaveHistory();await FlushWritesAsync();
                await Task.Run(()=>{Directory.CreateDirectory(Path.GetDirectoryName(backup)!);File.Move(path,backup);},ct);
            }
        }
        else
        {
            var files=record.Backups.ToArray();
            var hashes=new Dictionary<string,string>(record.Hashes);
            await Task.Run(async()=>
            {
                foreach(var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    if(!File.Exists(file.Value)) { if(File.Exists(file.Key) && hashes.TryGetValue(file.Key,out var hash) && await ArchiveService.HashAsync(file.Key,ct)==hash) continue;throw new IOException("撤回备份缺失或恢复位置有冲突。"); }
                    if(hashes.TryGetValue(file.Key,out var expectedHash) && await ArchiveService.HashAsync(file.Value,ct)!=expectedHash) throw new IOException("撤回备份已变化，已停止重做。");
                    if(File.Exists(file.Key)) throw new IOException("重做位置存在文件，已停止，未覆盖："+file.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(file.Key)!);File.Move(file.Value,file.Key);
                }
            },ct);
        }
        foreach(var g in Groups.Where(g=>ids.Contains(g.Id)).ToList()) Groups.Remove(g);
        foreach(var g in restored) {if(g.IsWorking){g.TaskState=GroupTaskState.Idle;g.TaskKind="";}}
        foreach(var g in restored.OrderBy(g=>record.Positions.GetValueOrDefault(g.Id,int.MaxValue)))
        {
            foreach(var photo in g.Photos) if(State.Assets.FirstOrDefault(a=>a.Id==photo.AssetId) is {} asset) photo.Attach(asset);
            Groups.Insert(Math.Min(record.Positions.GetValueOrDefault(g.Id,Groups.Count),Groups.Count),g);
        }
        if(Selected is null || !Groups.Contains(Selected))Selected=Groups.FirstOrDefault(g=>g.Id==groupId)??restored.FirstOrDefault()??Groups.FirstOrDefault();
        Save();await FlushWritesAsync();record.Undone=!redo;record.Phase="Ready";record.Sequence=DateTime.UtcNow.Ticks;SaveHistory();await FlushWritesAsync();ScheduleHistoryRetention(ids.ToArray());StructureUpdated?.Invoke();
    }
    public async Task RecoverEditHistoryAsync()
    {
        foreach(var record in History.Where(r=>r.Phase is "Undoing" or "Redoing").OrderBy(r=>r.Sequence).ToList())
        {
            var redo=record.Phase=="Redoing";
            // Keep the same partially executed record at the top for idempotent resumption.
            record.Undone=redo;record.Sequence=DateTime.UtcNow.Ticks;SaveHistory();
            await RestoreEditAsync(record.Before.Keys.Union(record.After.Keys).FirstOrDefault(),redo);
        }
    }
    private async Task ClearEmptyWorkspaceCachesAsync(bool purgeUndo)
    {
        try {
            await BackgroundImport;await Images.DrainAsync();if(Groups.Count!=0 || Database.PhotoOperations().Any(PhotoLifecycleService.Unfinished) || Store.Jobs().Any(j=>j.Status is "Pending" or "Interrupted"))return;
            foreach(var name in purgeUndo?new[]{"cache","clipboard","undo","managedphotos"}:new[]{"cache","clipboard"}) {var directory=Path.Combine(DataDirectory,name);if(Directory.Exists(directory)) { foreach(var entry in Directory.EnumerateFileSystemEntries(directory)) { if(Directory.Exists(entry))Directory.Delete(entry,true);else File.Delete(entry); } }}
            if(purgeUndo){History.Clear();SaveHistory();State.Assets.Clear();}Save();Images.ClearCompletedRequests();
        } catch(Exception error) {Status="缓存清理未完成："+error.Message;}
    }
    private const int HistoryLimit=10;
    private readonly HashSet<string> retentionGroups=[];
    private Task historyRetention=Task.CompletedTask;
    public void ScheduleHistoryRetention(params string[] ids)
    {
        retentionGroups.UnionWith(ids);
        if (historyRetention.IsCompleted) historyRetention=MaintainHistoryAsync();
    }
    private async Task MaintainHistoryAsync()
    {
        try
        {
            while (retentionGroups.Count>0 && !shutdown.IsCancellationRequested)
            {
                // Coalesce successive keystrokes and file-task completions.
                await Task.Delay(500,shutdown.Token);
                var ids=retentionGroups.ToArray();
                retentionGroups.Clear();
                var (jobs,operations)=await Task.Run(() => (Database.Jobs(),Database.PhotoOperations()),shutdown.Token);
                var editsToRemove=new HashSet<EditRecord>();
                var jobsToRemove=new HashSet<string>();
                var photosToRemove=new HashSet<string>();
                var edits=History.ToLookup(record => record.Id);
                var recordsByGroup=History.SelectMany(record => record.Before.Keys.Union(record.After.Keys)
                    .Select(id => (GroupId:id,Record:record))).ToLookup(item => item.GroupId,item => item.Record);
                var jobsByGroup=jobs.ToLookup(job=>job.GroupId);
                var photosByGroup=operations.ToLookup(operation=>operation.GroupId);
                foreach (var id in ids)
                {
                    if (Groups.FirstOrDefault(group=>group.Id==id) is not { IsWorking:false }) continue;
                    var records=recordsByGroup[id].ToArray();
                    var groupJobs=jobsByGroup[id];
                    var groupPhotos=photosByGroup[id];
                    if (records.Any(edit=>edit.Phase!="Ready") || groupJobs.Any(job=>job.Status is "Pending" or "Interrupted") ||
                        groupPhotos.Any(PhotoLifecycleService.Unfinished)) continue;
                    var linkedPhotoRecords=records.Select(edit=>edit.PhotoOperationId).ToHashSet();
                    var timeline=records.Select(edit => (edit.Sequence,Kind:0,edit.Id))
                        .Concat(groupJobs.Select(job => (job.CreatedAt.UtcTicks,Kind:1,job.Id)))
                        .Concat(groupPhotos.Where(op=>!linkedPhotoRecords.Contains(op.Id)).Select(op => (op.CreatedAt.UtcTicks,Kind:2,op.Id)));
                    foreach (var entry in timeline.OrderByDescending(entry=>entry.Item1).Skip(HistoryLimit))
                    {
                        switch (entry.Kind)
                        {
                            case 0:
                                var edit=edits[entry.Id].Single();
                                editsToRemove.Add(edit);
                                if (edit.PhotoOperationId.Length>0) photosToRemove.Add(edit.PhotoOperationId);
                                break;
                            case 1:jobsToRemove.Add(entry.Id);break;
                            case 2:photosToRemove.Add(entry.Id);break;
                        }
                    }
                }
                if (editsToRemove.Count>0) {DiscardEditRecords(editsToRemove);SaveHistory();}
                if (jobsToRemove.Count>0 || photosToRemove.Count>0)
                    Enqueue(()=>Database.DeleteCompletedOperations(jobsToRemove,photosToRemove));
            }
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
        catch (Exception error) { CrashJournal.Fault("History.Retention",error); }
    }
    public IReadOnlyList<EditRecord> GroupEdits(string id) => History
        .Where(record=>record.Before.ContainsKey(id) || record.After.ContainsKey(id))
        .OrderByDescending(record=>record.Sequence).Take(HistoryLimit).ToArray();
    public Task<List<PhotoFileOperation>> ReadPhotoOperationsAsync(string id) =>
        Task.Run(() => Database.PhotoOperations().Where(operation=>operation.GroupId==id).OrderByDescending(operation=>operation.CreatedAt).ToList());
    private void DiscardEditRecords(IReadOnlyCollection<EditRecord> discarded)
    {
        if (discarded.Count==0) return;
        foreach (var record in discarded) History.Remove(record);
        var retained=History.SelectMany(record=>record.Backups.Values).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var backups=discarded.SelectMany(record=>record.Backups.Values).Where(path=>!retained.Contains(path)).ToArray();
        if (backups.Length==0) return;
        var root=Path.Combine(DataDirectory,"undo");
        Enqueue(()=>
        {
            foreach (var path in backups)
            {
                try
                {
                    var file=Path.GetFullPath(path);
                    if (!file.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) ||
                        !File.Exists(file)) continue;
                    for (var dir=Path.GetDirectoryName(file);dir is not null && dir.Length>=root.Length;dir=Path.GetDirectoryName(dir))
                        if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                            throw new IOException("撤回备份目录是链接。");
                    File.Delete(file);
                }
                catch (Exception error) { CrashJournal.Fault("History.BackupCleanup",error); }
            }
        });
    }
    private void PurgeGroupHistory(IEnumerable<PhotoGroup> removed)
    {
        var removedGroups=removed.ToArray();
        var ids=removedGroups.Select(g=>g.Id).ToHashSet();
        DiscardEditRecords(History.Where(r=>r.Before.Keys.Union(r.After.Keys).Any(ids.Contains)).ToArray());
        Enqueue(() => Database.DeleteCompletedOperations(
            Database.Jobs().Where(job=>ids.Contains(job.GroupId)).Select(job=>job.Id).ToArray(),
            Database.PhotoOperations().Where(op=>ids.Contains(op.GroupId)).Select(op=>op.Id).ToArray()));
        var retained=Groups.SelectMany(g=>g.Photos).Select(p=>p.ThumbnailPath).Concat(Groups.SelectMany(g=>g.Photos).Select(p=>p.PreviewPath)).Concat(Groups.SelectMany(g=>g.Photos).Select(p=>p.AnalysisPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cacheRoot=Path.GetFullPath(Path.Combine(DataDirectory,"cache"))+Path.DirectorySeparatorChar;
        foreach(var photo in removedGroups.Where(g=>g.Archived).SelectMany(g=>g.Photos)) foreach(var path in new[]{photo.ThumbnailPath,photo.PreviewPath,photo.AnalysisPath})
            if(path.StartsWith(cacheRoot,StringComparison.OrdinalIgnoreCase)&&!retained.Contains(path)&&File.Exists(path)) File.Delete(path);
        foreach(var id in ids) { var clipboard=Path.Combine(DataDirectory,"clipboard",id);if(Directory.Exists(clipboard)) Directory.Delete(clipboard,true); }
        SaveHistory();Images.ClearCompletedRequests();
        if(Groups.Count==0) _=ClearEmptyWorkspaceCachesAsync(removedGroups.Any(group=>group.Archived));
    }
}
