using CarArchive.Core;
using CarArchive.Services;
using Microsoft.UI.Xaml.Media.Imaging;

namespace CarArchive;

public sealed partial class MainPage
{
    private const int PreviewEdge = 2048;
    private const int PreviewCount = 12;
    private readonly Dictionary<string, (string Path, BitmapImage Image)> readyPreviews = new();
    private CancellationTokenSource? lookaheadCancellation;

    private void ScheduleLookahead()
    {
        lookaheadCancellation?.Cancel();
        lookaheadCancellation?.Dispose();
        lookaheadCancellation = null;
        var index = displayed is null ? -1 : VM.Groups.IndexOf(displayed);
        if (categoryClosed || index < 0)
        {
            readyPreviews.Clear();
            return;
        }

        var window = VM.Groups.Skip(Math.Max(0, index - 2)).Take(Math.Min(index, 2) + 6).ToArray();
        var keep = window.SelectMany(group => group.Photos).Select(photo => photo.Id).ToHashSet();
        foreach (var stale in readyPreviews.Keys.Where(id => !keep.Contains(id)).ToArray())
            readyPreviews.Remove(stale);

        var ahead = VM.Groups.Skip(index + 1).Take(5).Select(PreferredPhoto).OfType<Photo>();
        var nearby = displayed!.Photos.Take(6);
        var behind = window.Take(Math.Min(index, 2)).Reverse().Select(PreferredPhoto).OfType<Photo>();
        var candidates = ahead.Concat(nearby).Concat(behind)
            .Where(photo => !PhotoService.IsVideo(photo)).DistinctBy(photo => photo.Id).ToArray();
        lookaheadCancellation = new();
        _ = WarmUpcomingAsync(candidates, lookaheadCancellation.Token);
    }

    private static Photo? PreferredPhoto(PhotoGroup group) =>
        group.Photos.FirstOrDefault(photo => photo.Id == group.LastViewedId)
        ?? group.Photos.FirstOrDefault(photo => photo.Id == group.RepresentativeId)
        ?? group.Photos.FirstOrDefault();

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
        readyPreviews.Remove(photo.Id);
        if (readyPreviews.Count >= PreviewCount) readyPreviews.Remove(readyPreviews.Keys.First());
        readyPreviews[photo.Id] = (photo.Path, image);
    }

    private async Task WarmUpcomingAsync(Photo[] candidates, CancellationToken ct)
    {
        try
        {
            await Task.Delay(80, ct);
            foreach (var photo in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if (photo.Id == loadedPhotoId || TryReadyPreview(photo, out _)) continue;
                var path = photo.Path;
                try
                {
                    var image = await LoadSharpPreviewAsync(photo, null, previewVersion, ct);
                    if (!ct.IsCancellationRequested && photo.Path == path) RememberPreview(photo, image);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    CrashJournal.Fault("Preview.Lookahead", error);
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}
