using CarArchive.Core;
using CarArchive.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace CarArchive;
public sealed partial class MainPage
{
    private void PreviewZoom_SizeChanged(object sender,SizeChangedEventArgs e) { PreviewHost.Width=Math.Max(1,e.NewSize.Width);PreviewHost.Height=Math.Max(1,e.NewSize.Height);DrawSavedCrop(); }
    private void Preview_WheelChanged(object sender,Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if(currentPhoto is null || PhotoService.IsVideo(currentPhoto)&&VideoPlayer.Visibility==Visibility.Visible) return;
        e.Handled=true;
        if(categoryClosed || !PreviewHost.IsHitTestVisible || drawing) return;
        var point=e.GetCurrentPoint(PreviewZoom);
        QueueWheel(point.Position.X,point.Position.Y,point.Properties.MouseWheelDelta);
    }
    private void QueueWheel(double x,double y,int delta)
    {
        wheelX=x;wheelY=y;
        wheelDelta=Math.Clamp(wheelDelta+delta,-1800,1800);
        if(wheelQueued)return;
        wheelQueued=true;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering+=ApplyWheel;
    }

    private int wheelDispatchVersion = -1;
    private int wheelDelta;
    private double wheelX,wheelY;
    private bool wheelQueued;
    private void ResetWheel()
    {
        if(wheelQueued) Microsoft.UI.Xaml.Media.CompositionTarget.Rendering-=ApplyWheel;
        wheelQueued=false;wheelDelta=0;wheelDispatchVersion=-1;
    }
    private void ApplyWheel(object? sender,object args)
    {
        // ChangeView can synchronously raise ViewChanged. Never mutate layout inside Rendering.
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering-=ApplyWheel;
        var version=wheelDispatchVersion=previewVersion;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            if (wheelDispatchVersion != version || version != previewVersion || categoryClosed) return;
            var delta=wheelDelta;
            ResetWheel();
            ApplyWheelDelta(delta);
        })) ResetWheel();
    }
    private void ApplyWheelDelta(int delta)
    {
        if(categoryClosed || !PreviewZoom.IsLoaded || PreviewZoom.XamlRoot is null || PreviewHost.ActualWidth<=0 || PreviewHost.ActualHeight<=0 || currentPhoto?.Id!=loadedPhotoId || !PreviewHost.IsHitTestVisible || drawing || delta==0)return;
        try
        {
            var old=PreviewZoom.ZoomFactor;
            var anchor=ZoomAnchor.At(PreviewZoom.HorizontalOffset,PreviewZoom.VerticalOffset,old,
                (float)(old*Math.Pow(1.2,delta/120d)),wheelX,wheelY,PreviewHost.ActualWidth,PreviewHost.ActualHeight,PreviewZoom.ViewportWidth,PreviewZoom.ViewportHeight);
            if(anchor.Zoom==old || !double.IsFinite(anchor.X+anchor.Y))return;
            CrashJournal.Trace("Preview.Zoom",displayed?.Id,(int)(anchor.Zoom*100));
            var changed=PreviewZoom.ChangeView(anchor.X,anchor.Y,anchor.Zoom,true);
            CrashJournal.Trace(changed?"Preview.Zoom.Applied":"Preview.Zoom.Deferred",displayed?.Id,previewVersion);
        }
        catch(Exception error){CrashJournal.Fault("Preview.Wheel",error,displayed?.Id);}
    }
    private async void VideoCrop_Click(object sender,RoutedEventArgs e) { if(currentPhoto is {} photo && PhotoService.IsVideo(photo)) await CaptureVideoFrameAsync(); }
    private void CapturePreviewVideoPosition()
    {
        if(currentPhoto is {} photo && PhotoService.IsVideo(photo) && VideoPlayer.Visibility==Visibility.Visible && VideoPlayer.MediaPlayer is {} player) {player.Pause();photo.VideoPositionSeconds=player.PlaybackSession.Position.TotalSeconds;}
    }
    private async System.Threading.Tasks.Task CaptureVideoFrameAsync()
    {
        if(currentPhoto is not { } photo || !PhotoService.IsVideo(photo)) return;
        var owner=displayed;CapturePreviewVideoPosition();
        var path=await VM.Images.DecodePathAsync(photo,default);
        if(owner is not null)VM.SaveGroup(owner);if(currentPhoto?.Id!=photo.Id || displayed!=owner)return;
        MainImage.Source=new BitmapImage(new System.Uri(path));MainImage.Visibility=Visibility.Visible;VideoPlayer.Visibility=Visibility.Collapsed;DrawSavedCrop();
    }
    private string? originalPreviewId;
    private int zoomLoadingVersion=-1;
    private async void PreviewZoom_Changed(object sender,ScrollViewerViewChangedEventArgs e)
    {
        if(!PreviewHost.IsHitTestVisible || PreviewZoom.ZoomFactor<=1 || currentPhoto is not { } photo || PhotoService.IsVideo(photo) || originalPreviewId==photo.Id || zoomLoadingVersion==previewVersion || categoryClosed) return;
        zoomLoadingVersion=previewVersion;
        var version=previewVersion;var token=previewCancellation?.Token??default;
        try
        {
            token.ThrowIfCancellationRequested();
            if(version!=previewVersion || PreviewZoom.ZoomFactor<=1 || categoryClosed)return;
            var path=photo.Path;
            CrashJournal.Trace("Preview.Native.Begin",displayed?.Id,version);
            var image=await ReadPreviewBitmapAsync(path,displayed?.Id,version,token,true);
            while(drawing && version==previewVersion)await Task.Delay(16,token);
            if(!categoryClosed && version==previewVersion && currentPhoto?.Id==photo.Id &&
               photo.Path==path && MainImage.IsLoaded && PreviewZoom.ZoomFactor>1)
            {
                CrashJournal.Trace("Preview.Native.Assign",displayed?.Id,Math.Max(image.PixelWidth,image.PixelHeight));
                MainImage.Source=image;originalPreviewId=photo.Id;DrawSavedCrop();
                CrashJournal.Trace("Preview.Native.Ready",displayed?.Id,version);
            }
        }
        catch(OperationCanceledException) { }
        catch(System.Exception error) { CrashJournal.Fault("Preview.ZoomDecode",error);if(version==previewVersion)VM.Status="原图缩放不可用："+error.Message; }
        finally{if(zoomLoadingVersion==version)zoomLoadingVersion=-1;}
    }
}
