using Windows.Storage;
using Windows.Storage.FileProperties;
namespace ArchiveBrowser;

sealed class ThumbnailCache(string data)
{
    readonly string folder=Path.Combine(data,"Thumbs");
    readonly SemaphoreSlim decode=new(4);
    readonly object gate=new();
    long bytes=-1;
    public int LimitMiB {get;set;}=4096;
    public async Task<string> Read(string path,bool large,CancellationToken ct){
        await decode.WaitAsync(ct);
        try{
            var info=new FileInfo(path);var width=large?1600u:360u;
            var key=LibraryPaths.Key(path+"|"+info.Length+"|"+info.LastWriteTimeUtc.Ticks+"|"+width);
            var cache=Path.Combine(folder,key+".img");
            byte[]? image=null;
            lock(gate){
                if(File.Exists(cache)){try{image=File.ReadAllBytes(cache);File.SetLastWriteTimeUtc(cache,DateTime.UtcNow);}catch(IOException){}}
            }
            if(image==null){
                var file=await StorageFile.GetFileFromPathAsync(path);
                using var thumb=await file.GetThumbnailAsync(ThumbnailMode.SingleItem,width,ThumbnailOptions.ResizeThumbnail);
                if(thumb==null||thumb.Type!=ThumbnailType.Image)return "";
                using var stream=thumb.AsStreamForRead();using var output=new MemoryStream();
                await stream.CopyToAsync(output,ct);image=output.ToArray();ct.ThrowIfCancellationRequested();
                lock(gate){
                    Directory.CreateDirectory(folder);
                    using var shared=CacheLock();
                    var marker=Path.Combine(folder,"usage");
                    bytes=File.Exists(marker)&&long.TryParse(File.ReadAllText(marker),out long known)?known:new DirectoryInfo(folder).EnumerateFiles("*.img").Sum(x=>x.Length);
                    File.Delete(marker);
                    if(!File.Exists(cache)){
                        var temp=cache+"."+Guid.NewGuid().ToString("N")+".tmp";
                        try{File.WriteAllBytes(temp,image);File.Move(temp,cache,false);bytes+=image.Length;}
                        catch(IOException)when(File.Exists(cache)){}finally{File.Delete(temp);}
                    }
                    Trim();File.WriteAllText(marker,bytes.ToString());
                }
            }
            string mime=image.Length>4&&image[0]==137?"image/png":image.Length>2&&image[0]==0x42&&image[1]==0x4d?"image/bmp":"image/jpeg";
            return "data:"+mime+";base64,"+Convert.ToBase64String(image);
        }finally{decode.Release();}
    }
    IDisposable CacheLock(){
        var m=new Mutex(false,@"Local\CarArchive.Thumbs."+LibraryPaths.Key(folder));
        try{m.WaitOne();}catch(AbandonedMutexException){}
        return new MutexLease(m);
    }
    sealed class MutexLease(Mutex mutex):IDisposable{public void Dispose(){mutex.ReleaseMutex();mutex.Dispose();}}
    public void ApplyLimit(int limit){lock(gate){LimitMiB=Math.Clamp(limit,64,32768);if(Directory.Exists(folder)){using var shared=CacheLock();bytes=new DirectoryInfo(folder).EnumerateFiles("*.img").Sum(f=>f.Length);Trim();File.WriteAllText(Path.Combine(folder,"usage"),bytes.ToString());}}}
    void Trim(){
        var limit=LimitMiB*1024L*1024;if(bytes<=limit)return;
        foreach(var file in new DirectoryInfo(folder).EnumerateFiles("*.img").OrderBy(f=>f.LastWriteTimeUtc)){
            try{var len=file.Length;file.Delete();bytes-=len;}catch(IOException){}
            if(bytes<=limit*0.8)break;
        }
    }
}