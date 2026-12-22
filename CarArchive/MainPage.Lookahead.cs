using CarArchive.Core;
using CarArchive.Services;

namespace CarArchive;

public sealed partial class MainPage
{
    // Only compressed source bytes live here. Never persist copies or use them for uploads.
    private const long LookaheadBudget=256L*1024*1024;
    private readonly Dictionary<string,(string Path,long Stamp,byte[] Bytes)> originals=new();
    private CancellationTokenSource? lookaheadCancellation;
    private readonly SemaphoreSlim originalReadGate=new(1,1);

    private void ScheduleLookahead()
    {
        lookaheadCancellation?.Cancel();
        lookaheadCancellation?.Dispose();
        lookaheadCancellation=null;
        var start=displayed is null?-1:VM.Groups.IndexOf(displayed);
        if(categoryClosed || start<0)
        {
            originals.Clear();
            return;
        }
        var window=VM.Groups.Skip(start).Take(6).ToArray();
        var keep=window.SelectMany(g=>g.Photos).Select(p=>p.Id).ToHashSet();
        foreach(var stale in originals.Keys.Where(k=>!keep.Contains(k)).ToArray())originals.Remove(stale);
        lookaheadCancellation=new();
        _=WarmUpcomingAsync(window,lookaheadCancellation.Token);
    }

    private async Task WarmUpcomingAsync(PhotoGroup[] window,CancellationToken ct)
    {
        try
        {
            await Task.Delay(160,ct);
            var groups=window.Skip(1).Select(group=>group.Photos
                .Where(p=>!PhotoService.IsVideo(p))
                .OrderByDescending(p=>p.Id==group.LastViewedId?2:p.Id==group.RepresentativeId?1:0)
                .ToArray()).ToArray();
            var used=originals.Values.Sum(x=>x.Bytes.LongLength);
            if(used>=LookaheadBudget)return;
            foreach(var photo in groups.SelectMany(g=>g.Take(1)).Concat(groups.SelectMany(g=>g.Skip(1))))
            {
                ct.ThrowIfCancellationRequested();
                var path=photo.Path;
                if(string.IsNullOrWhiteSpace(path) || originals.TryGetValue(photo.Id,out var old) && old.Path==path)continue;
                await originalReadGate.WaitAsync(ct);
                try
                {
                    var stamp=0L;
                    var bytes=await Task.Run(async()=>
                    {
                        await using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
                        stamp=File.GetLastWriteTimeUtc(path).Ticks;
                        var size=file.Length;
                        if(size==0 || size>LookaheadBudget-used)return null;
                        var data=new byte[(int)size];
                        await file.ReadExactlyAsync(data,ct);
                        return data;
                    },ct);
                    ct.ThrowIfCancellationRequested();
                    if(bytes is null || photo.Path!=path || !window.Any(g=>g.Photos.Contains(photo)))continue;
                    originals[photo.Id]=(path,stamp,bytes);
                    used+=bytes.Length;
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){continue;}
                finally {originalReadGate.Release();}
                if(used>=LookaheadBudget)return;
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex){CrashJournal.Fault("Preview.Lookahead",ex);}
    }
}
