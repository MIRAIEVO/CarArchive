using System.Text.Json;
using CarArchive.Core;

namespace CarArchive.ViewModels;

public sealed partial class MainViewModel
{
    private string namingRoot="";
    private Task? namingLoad;
    private int namingLoadVersion;
    public string NamingGuideDirectory=>NamingGuideStore.DirectoryFor(DataDirectory,State.Settings.ArchiveRoot);
    public async Task PrepareNamingGuideAsync()
    {
        while(true)
        {
            var root=State.Settings.ArchiveRoot;
            var load=EnsureNamingGuideAsync();await load;
            if(load==namingLoad && root.Equals(State.Settings.ArchiveRoot,StringComparison.OrdinalIgnoreCase))return;
        }
    }
    public Task EnsureNamingGuideAsync(bool force=false,bool backup=false)
    {
        var root=State.Settings.ArchiveRoot;
        if(root.Length==0)
        {
            if(!force && namingRoot.Equals(root,StringComparison.OrdinalIgnoreCase) && ReferenceEquals(Naming.Guide,BuiltInNamingGuide.Load()) && namingLoad is not null) return namingLoad;
            namingRoot=root;++namingLoadVersion;
            var guide=BuiltInNamingGuide.Load();
            Naming.Guide=guide;
            var builtInDirectory=NamingGuideStore.DirectoryFor(DataDirectory,root);
            return namingLoad=Task.Run(()=>
            {
                guide.PrepareIndex();
                NamingGuideStore.Save(builtInDirectory,guide,new WorkspaceState());
            },shutdown.Token);
        }
        if(!force && namingLoad is not null && namingRoot.Equals(root,StringComparison.OrdinalIgnoreCase)) return namingLoad;
        var preceding=namingLoad;
        namingRoot=root;var version=++namingLoadVersion;
        var directory=NamingGuideStore.DirectoryFor(DataDirectory,root);
        return namingLoad=LoadAsync();
        async Task LoadAsync()
        {
            try
            {
                if(preceding is not null) { try { await preceding; } catch { } }
                await FlushWritesAsync();
                if(version!=namingLoadVersion || !root.Equals(State.Settings.ArchiveRoot,StringComparison.OrdinalIgnoreCase))return;
                var snapshot=State.SnapshotNaming();
                snapshot.Groups=Groups.Where(group=>group.Archived).Select(group=>new PhotoGroup
                    {Id=group.Id,Archived=group.Archived,FolderName=group.FolderName,TargetBrand=group.TargetBrand,Confirmed=group.Confirmed.Clone()}).ToList();
                var guide=await Task.Run(()=>
                {
                    NamingGuide Prepare(NamingGuide? local)
                    {
                        var result=BuiltInNamingGuide.Compose(local);
                        result.PrepareIndex();
                        return result;
                    }
                    if(!Directory.Exists(root))
                    {
                        var builtIn=Prepare(null);
                        NamingGuideStore.Save(directory,builtIn,new WorkspaceState());
                        return builtIn;
                    }
                    NamingGuide? old=null;
                    try { old=NamingGuideStore.Load(directory,root); }
                    catch(Exception error) when(error is IOException or JsonException or InvalidDataException) { /* Preserve and rebuild below. */ }
                    var jobs=Store.Jobs();
                    if(!force && old is not null && NamingGuideStore.IsFresh(old,snapshot,jobs)) return Prepare(old);
                    Directory.CreateDirectory(directory);
                    var marker=Path.Combine(directory,"upgrade-1.3.backed-up");
                    if(!File.Exists(marker)) { Database.BackupNamingData();File.WriteAllText(marker,DateTime.UtcNow.ToString("O")); }
                    var stamp=DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
                    if(backup) File.WriteAllText(Path.Combine(directory,"naming-records-backup-"+stamp+".json"),JsonSerializer.Serialize(new { snapshot.Names,snapshot.Rules,snapshot.BrandFolders,snapshot.NamingSamples,snapshot.LocalNamingRules },StateStore.Json));
                    if(backup && File.Exists(Path.Combine(directory,"naming-guide.json"))) File.Copy(Path.Combine(directory,"naming-guide.json"),Path.Combine(directory,"naming-guide.backup-"+stamp+".json"));
                    if(backup) foreach(var pattern in new[]{"naming-records-backup-*.json","naming-guide.backup-*.json"}) foreach(var stale in Directory.EnumerateFiles(directory,pattern).OrderByDescending(File.GetLastWriteTimeUtc).Skip(5)) File.Delete(stale);
                    var built=NamingGuideBuilder.Build(root,snapshot,jobs,shutdown.Token);
                    NamingGuideStore.Save(directory,built,snapshot);return Prepare(built);
                },shutdown.Token);
                if(version==namingLoadVersion && State.Settings.ArchiveRoot.Equals(root,StringComparison.OrdinalIgnoreCase))
                    Naming.Guide=guide;
            }
            catch { if(version==namingLoadVersion) namingLoad=null;throw; }
        }
    }
}
