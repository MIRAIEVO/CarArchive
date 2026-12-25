using CarArchive.Core;
using CarArchive.Services;
using Microsoft.UI.Xaml.Media.Imaging;

namespace CarArchive;

public sealed partial class MainPage
{
    // XAML objects stay on the dispatcher. Only compressed, uncropped frames cross threads.
    private const int PreviewEdge = 2048;
    private const long PackedBudget = 384L << 20;
    private const long PixelBudget = 64L << 20; // 256 MiB BGRA
    private readonly Dictionary<string, (string Path, BitmapImage Image)> readyPreviews = new();
    private readonly Dictionary<string, (string Path, byte[] Data)> packedFrames = new();
    private readonly Dictionary<string, (string Path, Task<byte[]> Job)> pendingFrames = new();
    private readonly CancellationTokenSource lookaheadCancellation = new();
    private readonly Queue<Photo> warmQueue = new();
    private readonly HashSet<string> hotPhotos = new();
    private readonly HashSet<string> activeWarmers = new();
    private readonly HashSet<string> failedFrames = new();
    private bool schedulePending;
    private long packedBytes;
    private bool packedFull;

    private static Photo? PreferredPhoto(PhotoGroup group) =>
        group.Photos.FirstOrDefault(photo => photo.Id == group.LastViewedId)
        ?? group.Photos.FirstOrDefault(photo => photo.Id == group.RepresentativeId)
        ?? group.Photos.FirstOrDefault();

    private void ScheduleLookahead()
    {
        if (categoryClosed || schedulePending) return;
        schedulePending = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, RebuildWarmQueue);
    }

    private void RebuildWarmQueue()
    {
        schedulePending = false;
        if (categoryClosed) return;
        warmQueue.Clear();
        hotPhotos.Clear();
        var groups = VM.Groups.ToArray();
        var live = groups.SelectMany(g => g.Photos).Select(p => p.Id).ToHashSet();
        foreach (var id in readyPreviews.Keys.Where(id => !live.Contains(id)).ToArray()) readyPreviews.Remove(id);
        foreach (var id in packedFrames.Keys.Where(id => !live.Contains(id)).ToArray())
            if (packedFrames.Remove(id, out var old)) packedBytes -= old.Data.Length;
        if (packedBytes < PackedBudget - (4L << 20)) packedFull = false;
        failedFrames.IntersectWith(live);
        var index = Array.IndexOf(groups, displayed);
        if (index < 0) return;
        var visible = GroupList.ItemsPanelRoot as Microsoft.UI.Xaml.Controls.ItemsStackPanel;
        var first = Math.Max(0, visible?.FirstVisibleIndex ?? 0);
        var count = Math.Clamp((visible?.LastVisibleIndex ?? -1) - first + 1, 0, 36);
        var covers = groups.Select(PreferredPhoto).ToArray();
        var near = covers.Skip(index+1).Take(3).Concat(covers.Take(index).TakeLast(2).Reverse())
            .Concat(covers.Skip(first).Take(count)).Concat(displayed!.Photos.Take(8))
            .Concat(covers.Skip(index+4).Take(5)).OfType<Photo>().DistinctBy(p => p.Id).Take(20).ToArray();
        foreach (var p in near) hotPhotos.Add(p.Id);
        // Reorder waiting work without cancelling in-flight HEIC decodes on every click.
        foreach (var p in near.Concat(covers.OfType<Photo>()).DistinctBy(p => p.Id))
        {
            if (p.Id == loadedPhotoId || activeWarmers.Contains(p.Id) || failedFrames.Contains(p.Id)
                || PhotoService.IsVideo(p) || TryReadyPreview(p, out _)) continue;
            if (hotPhotos.Contains(p.Id) || (!packedFull && !HasFrame(p))) warmQueue.Enqueue(p);
        }
        while (activeWarmers.Count < 2 && warmQueue.Count > 0) _ = WarmUpcomingAsync();
    }

    private bool HasFrame(Photo photo) => packedFrames.TryGetValue(photo.Id, out var f) && f.Path == photo.Path;

    private bool TryReadyPreview(Photo photo, out BitmapImage image)
    {
        if (readyPreviews.TryGetValue(photo.Id, out var ready) && ready.Path == photo.Path)
        {
            image = ready.Image;
            return true;
        }
        image = null!;
        return false;
    }

    private void RememberPreview(Photo photo, BitmapImage image)
    {
        readyPreviews[photo.Id] = (photo.Path, image);
        while (readyPreviews.Count > 32 || readyPreviews.Values.Sum(v => (long)v.Image.PixelWidth * v.Image.PixelHeight) > PixelBudget)
        {
            var victim = readyPreviews.Keys.Where(k => k != loadedPhotoId && k != photo.Id)
                .OrderBy(k => hotPhotos.Contains(k)).FirstOrDefault();
            if (victim is null) break;
            readyPreviews.Remove(victim);
        }
    }

    private static async Task<BitmapImage> UnpackAsync(byte[] data)
    {
        using var stream = new MemoryStream(data, false).AsRandomAccessStream();
        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        return image;
    }

    private async Task WarmUpcomingAsync()
    {
        var token = lookaheadCancellation.Token;
        while (!categoryClosed && warmQueue.TryDequeue(out var photo))
        {
            var id = photo.Id;
            var path = photo.Path;
            if (id == loadedPhotoId || !activeWarmers.Add(id)) continue;
            try
            {
                byte[] data;
                if (HasFrame(photo)) data = packedFrames[id].Data;
                else
                {
                    if (packedFull && !hotPhotos.Contains(id)) continue;
                    var job = PhotoService.BuildScreenPreviewAsync(path, PreviewEdge, token);
                    pendingFrames[id] = (path, job);
                    data = await job;
                    if (categoryClosed || path != photo.Path || !VM.Groups.Any(g => g.Photos.Contains(photo))) continue;
                    if (packedFrames.Remove(id, out var stale)) packedBytes -= stale.Data.Length;
                    if (packedBytes + data.Length <= PackedBudget)
                    {
                        packedFrames[id] = (path, data);
                        packedBytes += data.Length;
                    }
                    else packedFull = true;
                }
                if (!hotPhotos.Contains(id) || id == loadedPhotoId) continue;
                var decoded = await UnpackAsync(data);
                if (!categoryClosed && photo.Path == path && VM.Groups.Any(g => g.Photos.Contains(photo)))
                    RememberPreview(photo, decoded);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { failedFrames.Add(id); CrashJournal.Fault("Preview.Warm", error); }
            finally { pendingFrames.Remove(id); activeWarmers.Remove(id); }
        }
    }
}
