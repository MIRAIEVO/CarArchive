using ArchiveBrowser;
using CarArchive.Core;

namespace CarArchive.ViewModels;

public sealed partial class MainViewModel
{
    public IReadOnlyList<BrandModelRow> ArchivedBrandRows(string root,string brand)
    {
        var owner=Path.Combine(root,brand);
        var result=new List<BrandModelRow>();
        // The gallery asks on the dispatcher. It receives a detached snapshot before doing I/O.
        foreach (var group in Groups.Where(group=>group.Archived))
        {
            var photo=group.Photos.FirstOrDefault(photo=>!photo.Excluded && Path.IsPathFullyQualified(photo.Path));
            if (photo is null || Path.GetDirectoryName(photo.Path) is not {} folder ||
                !string.Equals(Path.GetDirectoryName(folder),owner,StringComparison.OrdinalIgnoreCase)) continue;
            var row=BrandModelRow.FromIdentity(Path.GetFileName(folder),group.Confirmed,brand);
            if (row.Series.Length+row.Code.Length+row.Years.Length+row.Phase.Length>0) result.Add(row);
        }
        return result;
    }

    private async Task<string> TryWriteBrandCatalogAsync(BrandCatalogWrite write)
    {
        try
        {
            await Task.Run(()=>
            {
                var modelPath=LibraryPaths.Resolve(write.Root,Path.Combine(write.Brand,write.Row.Folder),2,2);
                if (Directory.Exists(modelPath)) BrandWorkbook.EnsureRows(Path.GetDirectoryName(modelPath)!,[write.Row]);
                else if (!Directory.Exists(write.Root)) throw new IOException("归档根目录暂不可用。");
                Database.CompleteBrandCatalogWrite(write.JobId);
            });
            return "";
        }
        catch (Exception error)
        {
            CrashJournal.Fault("Archive.Catalog.Sync",error);
            return "车型资料待同步，可从菜单重试。"+error.Message;
        }
    }

    public async Task ReportPendingBrandCatalogWritesAsync()
    {
        try
        {
            var pending=await Task.Run(Database.PendingBrandCatalogWrites,shutdown.Token);
            if (pending.Count>0) Status+=" · "+pending.Count+" 项车型资料待同步，可从菜单重试。";
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
        catch (Exception error) {CrashJournal.Fault("Archive.Catalog.Status",error);}
    }

    public async Task RetryBrandCatalogWritesAsync(bool reportEmpty=false)
    {
        try
        {
            var pending=await Task.Run(Database.PendingBrandCatalogWrites,shutdown.Token);
            if (pending.Count==0)
            {
                if (reportEmpty) Status="没有待同步的车型资料。";
                return;
            }
            var warnings=new List<string>();
            foreach (var group in pending.GroupBy(write=>write.Root,StringComparer.OrdinalIgnoreCase))
            {
                using var lease=await RootWriter.EnterAsync(group.Key,shutdown.Token);
                foreach (var write in group)
                {
                    var warning=await TryWriteBrandCatalogAsync(write);
                    if (warning.Length>0) warnings.Add(warning);
                }
            }
            Status=warnings.Count==0?"车型资料已同步。":warnings[0];
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
        catch (Exception error)
        {
            CrashJournal.Fault("Archive.Catalog.Retry",error);
            Status="车型资料同步未完成："+error.Message;
        }
    }
}
