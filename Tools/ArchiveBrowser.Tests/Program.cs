using System.Diagnostics;
using System.Text.Json;
using ArchiveBrowser;
using CarArchive.Core;
using Microsoft.Data.Sqlite;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
namespace ArchiveBrowser;
internal class GalleryView{public static string Install=>AppContext.BaseDirectory;}
internal static class Program{
    static void Check(bool test,string message){if(!test)throw new Exception(message);Console.WriteLine("PASS "+message);}
    static async Task<byte[]> Sample(){
        using var stream=new InMemoryRandomAccessStream();var enc=await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId,stream);
        byte[] pixels=Enumerable.Repeat((byte)155,64*64*4).ToArray();enc.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,64,64,96,96,pixels);await enc.FlushAsync();
        stream.Seek(0);using var dest=new MemoryStream();await stream.AsStreamForRead().CopyToAsync(dest);return dest.ToArray();
    }
    static async Task Main(string[] args){
        var home=Path.Combine(Path.GetTempPath(),"cararchive2-qa-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(home);Console.WriteLine("Fixture "+home);
        var lib=Path.Combine(home,"Library");var data=Directory.CreateDirectory(Path.Combine(home,"BrowseData")).FullName;
        string a=Directory.CreateDirectory(Path.Combine(lib,"Audi","Avant")).FullName,b=Directory.CreateDirectory(Path.Combine(lib,"BMW","Touring")).FullName;
        var jpg=await Sample();var source=Path.Combine(a,"sample.jpg");File.WriteAllBytes(source,jpg);File.WriteAllText(Path.Combine(b,"sample.jpg"),"different original");
        var cat=new Catalog(lib,data);await cat.ScanAsync(default);Check(cat.Status=="索引已就绪",cat.Status);
        var json=JsonSerializer.SerializeToElement(cat.Query(JsonSerializer.SerializeToElement(new{})));Check(json.GetProperty("total").GetInt32()==2,"real folder index");
        cat.Label([source],"Tokyo");json=JsonSerializer.SerializeToElement(cat.Query(JsonSerializer.SerializeToElement(new{brand="Audi",place="tokyo",kind=".jpg"})));Check(json.GetProperty("total").GetInt32()==1,"combined filters + manual location");
        Check(Geography.Find(35.68,139.76).Contains("日本"),"offline GPS country and city");
        var coverDir=Directory.CreateDirectory(Path.Combine(lib,"Cover Fixture","Car")).FullName;
        var older=Path.Combine(coverDir,"older.jpg");
        var newer=Path.Combine(coverDir,"newer.jpg");
        File.WriteAllBytes(older,jpg);File.WriteAllBytes(newer,jpg);File.WriteAllText(Path.Combine(coverDir,"newest.mp4"),"video");
        File.SetLastWriteTimeUtc(older,DateTime.UtcNow.AddDays(-2));
        File.SetLastWriteTimeUtc(newer,DateTime.UtcNow.AddDays(-1));
        await cat.ScanAsync(default);
        var cover=JsonSerializer.SerializeToElement(cat.Covers("Cover Fixture")).GetProperty("Car");
        Check(cover.GetProperty("path").GetString()!.EndsWith("newer.jpg")&&cover.GetProperty("count").GetInt32()==3,"latest photo covers, excluding newer video");
        var cache=new ThumbnailCache(data);Check((await cache.Read(source,false,default)).StartsWith("data:image"),"actual Windows photo thumbnail");
        var thumbDir=Path.Combine(data,"Thumbs");for(var i=0;i<7;i++){using var s=File.OpenWrite(Path.Combine(thumbDir,i+".img"));s.SetLength(10*1024*1024);}
        cache.ApplyLimit(64);Check(new DirectoryInfo(thumbDir).GetFiles("*.img").Sum(x=>x.Length)<=64L*1024*1024*0.8,"cache eviction");
        var jobs=new FileJobs(data);var cp=jobs.Plan(lib,"copy",[source],b);await jobs.Execute(cp,"",cat,default);
        Check(File.ReadAllBytes(cp.Items[0].Destination).SequenceEqual(jpg)&&File.Exists(source)&&File.ReadAllText(Path.Combine(b,"sample.jpg"))=="different original","copy and collision preserve both files");
        var mv=jobs.Plan(lib,"merge",[source],b,a);using(var stop=new CancellationTokenSource()){stop.Cancel();try{await jobs.Execute(mv,"",cat,stop.Token);}catch(OperationCanceledException){}}
        await jobs.Execute(jobs.Pending(lib).Single(),"",cat,default);Check(!Directory.Exists(a)&&File.ReadAllBytes(mv.Items[0].Destination).SequenceEqual(jpg),"resume cross-brand merge");
        try{LibraryPaths.Resolve(lib,Path.Combine(home,"outside.txt"),3,3);throw new Exception("escape accepted");}catch(IOException){Console.WriteLine("PASS path escape rejected");}
        using(var held=await RootWriter.EnterAsync(lib)){using var stop=new CancellationTokenSource(100);try{using var ignored=await RootWriter.EnterAsync(lib,stop.Token);throw new Exception("double lease");}catch(OperationCanceledException){Console.WriteLine("PASS root writers mutually exclusive");}}
        var stageArg=Array.IndexOf(args,"--stage");
        if(stageArg>=0){
            var parent=Directory.CreateDirectory(Path.Combine(args[stageArg+1],"test-"+Guid.NewGuid().ToString("N"))).FullName;
            string original=mv.Items[0].Destination;
            var x=jobs.Plan(lib,"transfer",[original],parent);
            await jobs.Execute(x,parent,null,default);
            Check(!File.Exists(original)&&File.ReadAllBytes(x.Items[0].Destination).SequenceEqual(jpg),"cross-volume verified handoff");
            var recovered=jobs.Pending(lib).Single();jobs.RollbackTransfer(recovered,parent,default);
            Check(File.ReadAllBytes(original).SequenceEqual(jpg)&&!Directory.Exists(parent),"restore interrupted handoff to original location");
        }
        if(args.Contains("--benchmark")){
            var dir=Directory.CreateDirectory(Path.Combine(lib,"Bench","Model")).FullName;for(var i=0;i<30000;i++)using(File.Create(Path.Combine(dir,i+".jpg"))){}
            using var stop=new CancellationTokenSource();var scan=Task.Run(()=>cat.ScanAsync(stop.Token));while(!scan.IsCompleted&&cat.Status!="正在补充拍摄日期与地点")await Task.Delay(50);
            Console.WriteLine("Index status: "+cat.Status);stop.Cancel();await scan;var query=JsonSerializer.SerializeToElement(new{brand="Bench",model="Model",kind=".jpg",after="2000-01-01"});
            var times=new List<double>();for(int i=0;i<22;i++){var sw=Stopwatch.StartNew();json=JsonSerializer.SerializeToElement(cat.Query(query));if(i>1)times.Add(sw.Elapsed.TotalMilliseconds);}
            Check(json.GetProperty("total").GetInt32()==30000,"30000 indexed items");Console.WriteLine("Warm query p95: "+times.Order().ElementAt(18).ToString("F1")+" ms");
        }
        var db=new StateStore(Path.Combine(home,"ClassifierData"));var config=db.Load();config.Settings.ArchiveRoot=lib;db.Save(config);
        if(args.Contains("--keep"))Console.WriteLine("UI_FIXTURE="+home);
        else {SqliteConnection.ClearAllPools(); /* fixture is left for inspection and OS temp cleanup */ }
    }
}