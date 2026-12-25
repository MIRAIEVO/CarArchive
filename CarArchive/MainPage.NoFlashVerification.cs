#if DEBUG
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using CarArchive.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using System.Text.Json;
namespace CarArchive;
public sealed partial class MainPage
{
 private async Task VerifyNoFlashAsync(string directory)
 {
  Directory.CreateDirectory(directory);var checks=new List<string>();void Check(bool value,string label){if(!value)throw new Exception(label);checks.Add(label);}
  try
  {
   var a=await FixtureImageAsync(Path.Combine(directory,"portrait.jpg"),800,1600);await VM.ImportAsync([a],true,default);await VM.BackgroundImport;var first=VM.Selected!;RenderSelection();await Task.Delay(600);
   var b=await FixtureImageAsync(Path.Combine(directory,"landscape.jpg"),5200,2600);await VM.ImportAsync([b],true,default);await VM.BackgroundImport;var second=VM.Selected!;RenderSelection();await Task.Delay(600);
   Windows.ApplicationModel.DataTransfer.DataPackage? copy=null;
   clipboardWriter=p=>copy=p;
   second.Photos[0].Crop=new(.25,.25,.5,.5);
   var copyWatch=System.Diagnostics.Stopwatch.StartNew();
   var preparing=CopyVerificationAsync();
   Check(copy!=null,$"Clipboard supplied synchronously in {copyWatch.ElapsedMilliseconds} ms");
   var view=copy!.GetView();
   var bitmap=view.GetBitmapAsync();
   var files=view.GetStorageItemsAsync();
   using(var stream=await (await bitmap).OpenReadAsync())
   {
       var decoder=await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
       Check(decoder.PixelWidth==2600 && decoder.PixelHeight==1300,"Immediate paste resolves current full-resolution crop");
   }
   Check((await files).Count==1 && (await view.GetTextAsync()).Contains("JSON"),"Immediate file and prompt paste");
   await preparing;
   second.Photos[0].Crop=null;
   for(int frame=0;frame<60;frame++)
   {
       for(int i=0;i<12;i++)QueueWheel(120,120,frame%2==0?120:-120);
       await NextLayoutFrameAsync();
   }
   await Task.Delay(180);
   Check(!wheelQueued && PreviewZoom.ZoomFactor is >=1 and <=8,"720 wheel samples drained with bounded zoom");
   PreviewZoom.ChangeView(120,180,2.5f,true);await Task.Delay(220);
   for(int n=0;n<150 && originalPreviewId!=second.Photos[0].Id;n++)await Task.Delay(20);
   Check(MainImage.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage {PixelWidth:5200, PixelHeight:2600},"Zoom uses native 5200x2600 pixels");
   var oldZoom=PreviewZoom.ZoomFactor;var oldX=PreviewZoom.HorizontalOffset;var oldY=PreviewZoom.VerticalOffset;
   Check(oldZoom>1&&oldX>0&&oldY>0,"The original viewport is zoomed and panned");
   Check(readyPreviews.ContainsKey(first.Photos[0].Id), "Previous group retains a decoded sharp preview");
   var watch=System.Diagnostics.Stopwatch.StartNew();
   var oldSource=MainImage.Source;var oldBounds=ImageRect();
   GroupList.SelectedItem=first;
   Check(PreviewZoom.ZoomFactor==oldZoom&&PreviewZoom.HorizontalOffset==oldX&&PreviewZoom.VerticalOffset==oldY,"Old zoom and pan remain until the cover is presented");
   var image=PreviewTransitionCover.Children.OfType<Microsoft.UI.Xaml.Controls.Image>().FirstOrDefault();
   Check(image is not null&&ReferenceEquals(image.Source,oldSource)&&Math.Abs(image.Width-oldBounds.Width*oldZoom)<1&&Math.Abs(Canvas.GetLeft(image)-(oldBounds.X*oldZoom-oldX))<2&&Math.Abs(Canvas.GetTop(image)-(oldBounds.Y*oldZoom-oldY))<2,"Cover reuses the decoded image at the same zoom and pan");
   Check(ThumbnailTransitionCover.Visibility==Visibility.Visible&&ThumbnailTransitionCover.Children.Count>0,"Old thumbnail strip remains covering items-source rebuild");
   Check(PreviewTransitionCover.Visibility==Visibility.Visible&&PreviewTransitionCover.Background is SolidColorBrush {Color.A:255},"The full cover includes opaque letterboxing");
   Check(ElementCompositionPreview.GetElementVisual(PreviewSurface).Opacity==1&&ElementCompositionPreview.GetElementVisual(ThumbnailSurface).Opacity==1,"Live preview surfaces never fade to transparent");
   var expected=readyPreviews[first.Photos[0].Id].Image;
   while(!ReferenceEquals(MainImage.Source,expected) && watch.ElapsedMilliseconds<600)await Task.Delay(5);
   Check(ReferenceEquals(MainImage.Source,expected) && expected.PixelHeight>=1600,
       $"First new image uses the decoded sharp preview ({watch.ElapsedMilliseconds} ms)");
   await Task.Delay(600);Check(PreviewTransitionCover.Visibility==Visibility.Collapsed&&ThumbnailTransitionCover.Visibility==Visibility.Collapsed,"Covers removed after new frames render");
   var noBlankFrame=true;
   for(var i=0;i<240;i++){GroupList.SelectedItem=i%2==0?second:first;noBlankFrame&=MainImage.Source is not null;await Task.Delay(i%12==0?250:8);}
   Check(noBlankFrame,"240 selection changes retain a decoded bitmap");
   await Task.Delay(700);Check(VM.Selected==first&&loadedPhotoId==first.Photos[0].Id&&PreviewHost.IsHitTestVisible,"Latest frame and crop remain active after rapid switches");
   Check(PreviewTransitionCover.Children.Count==0&&ThumbnailTransitionCover.Children.Count==0,"Overlays release their images after the final switch");
   var heicFixture=Environment.GetEnvironmentVariable("CARARCHIVE_HEIC_FIXTURE");
   if(!string.IsNullOrWhiteSpace(heicFixture))
   {
       var file=Path.Combine(directory,"cold.heic");
       File.Copy(heicFixture,file);
       watch.Restart();
       await VM.ImportAsync([file],true,default);
       var heic=VM.Selected!;
       RenderSelection();
       var neverThumbnail=true;
       while(!readyPreviews.ContainsKey(heic.Photos[0].Id) && watch.ElapsedMilliseconds<4000)
       {
           if(MainImage.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage pending)
               neverThumbnail &= Math.Max(pending.PixelWidth,pending.PixelHeight)>256;
           await Task.Delay(10);
       }
       Check(neverThumbnail,"Cold HEIC never displays a thumbnail");
       var dimensions = readyPreviews.TryGetValue(heic.Photos[0].Id,out var sharp)
           ? (sharp.Image.PixelWidth,sharp.Image.PixelHeight) : (0,0);
       Check(Math.Max(dimensions.Item1,dimensions.Item2)>=1600,
           $"Cold HEIC sharp preview {dimensions.Item1}x{dimensions.Item2} ({watch.ElapsedMilliseconds} ms including import)");
   }
   var batch = new List<PhotoGroup>();
   for (int i=0;i<44;i++)
   {
       var g=new PhotoGroup();
       g.Photos.Add(new Photo { Path=a, OriginalPath=a });
       VM.Groups.Add(g);
       batch.Add(g);
   }
   for(int n=0;n<400 && !batch.All(g=>HasFrame(g.Photos[0]));n++) await Task.Delay(25);
   Check(batch.All(g=>HasFrame(g.Photos[0])), "44 nonlocal groups prepared beyond the decoded window");
   foreach (var target in new[]{43,21,35,1,27})
   {
       var group=batch[target];
       var id=group.Photos[0].Id;
       var packedOnly=!readyPreviews.ContainsKey(id);
       watch.Restart();
       GroupList.SelectedItem=group;
       while ((loadedPhotoId!=id || previewLoading) && watch.ElapsedMilliseconds<2000) await Task.Delay(4);
       Check(loadedPhotoId==id && MainImage.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage {PixelHeight:1600}
           && !previewLoading, $"Jump {target}, packedOnly={packedOnly}: {watch.ElapsedMilliseconds} ms");
   }
   Check(VM.State.BatchCalls==0,"Zero API calls");File.WriteAllText(Path.Combine(directory,"result.json"),JsonSerializer.Serialize(new{Status="Passed",Checks=checks},StateStore.Json));
  }
  catch(Exception e){File.WriteAllText(Path.Combine(directory,"result.json"),JsonSerializer.Serialize(new{Status="Failed",Checks=checks,Error=e.ToString()},StateStore.Json));}
 }
}
#endif
