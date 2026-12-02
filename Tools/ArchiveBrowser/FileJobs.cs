using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Text.Json;
namespace ArchiveBrowser;

public sealed record Item(string Source,string Destination,long Size,long Stamp)
{
    public string Digest {get;set;}="";
    public string Phase {get;set;}="planned";
    public void Check(){
        var f=new FileInfo(Source);
        if(!f.Exists||f.Length!=Size||f.LastWriteTimeUtc.Ticks!=Stamp)throw new IOException("源文件发生变化："+Source);
    }
}
public sealed record Job(string Id,string Root,string Action,string SourceFolder,List<Item> Items){public bool RollingBack {get;set;}}
public sealed class FileJobs(string data)
{
    string Log(string id)=>Path.Combine(data,"Operations",Guid.ParseExact(id,"N").ToString("N")+".json");
    public Job[] Pending(string root){
        var dir=Path.Combine(data,"Operations");return Directory.Exists(dir)?Directory.GetFiles(dir,"*.json").Select(Load).Where(j=>LibraryPaths.Same(j.Root,root)).ToArray():[];
    }
    public Job Plan(string root,string action,string[] paths,string dest,string merge="")
    {
        if(action is not ("copy" or "move" or "recycle" or "merge" or "transfer"))throw new IOException("未知文件操作。");
        if(paths.Length==0&&action!="merge")throw new IOException("请选择文件。");
        if(action=="merge"&&LibraryPaths.Same(merge,dest))throw new IOException("不能合并到同一个车型。");
        var id=Guid.NewGuid().ToString("N");var reserved=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var items=new List<Item>();
        foreach(var p in paths.Distinct(StringComparer.OrdinalIgnoreCase)){
            var src=LibraryPaths.Resolve(root,p,3,3);var f=new FileInfo(src);
            if(action!="merge"&&!LibraryPaths.Media(src))throw new IOException("此文件类型不能参与操作。");
            if(!f.Exists)throw new FileNotFoundException("文件已不存在。",src);
            if(action=="move"&&LibraryPaths.Same(Path.GetDirectoryName(src)!,dest))throw new IOException("文件已在目标车型中。");
            var target=action=="recycle"?"":LibraryPaths.Unique(Path.Combine(dest,f.Name),reserved);
            items.Add(new(src,target,f.Length,f.LastWriteTimeUtc.Ticks));
        }
        var job=new Job(id,root,action,merge,items);Save(job);return job;
    }
    void Save(Job j)=>LibraryPaths.WriteJson(Log(j.Id),j);
    SqliteConnection Steps(Job j){
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Log(j.Id)+".steps",Pooling=false}.ToString());db.Open();return db;
    }
    Job Load(string path){
        var j=JsonSerializer.Deserialize<Job>(File.ReadAllText(path))!;
        if(File.Exists(Log(j.Id)+".steps")){
            using var db=Steps(j);using var c=db.CreateCommand();
            c.CommandText="CREATE TABLE IF NOT EXISTS progress(source TEXT PRIMARY KEY,phase TEXT,hash TEXT)";c.ExecuteNonQuery();
            c.CommandText="SELECT source,phase,hash FROM progress";var items=j.Items.ToDictionary(x=>x.Source,StringComparer.OrdinalIgnoreCase);
            using var r=c.ExecuteReader();while(r.Read()){var item=items[r.GetString(0)];item.Phase=r.GetString(1);item.Digest=r.GetString(2);}
        }
        return j;
    }
    static void Progress(SqliteCommand c,Item e){c.Parameters[0].Value=e.Source;c.Parameters[1].Value=e.Phase;c.Parameters[2].Value=e.Digest;c.ExecuteNonQuery();}
    public void Finish(Job j){File.Delete(Log(j.Id));File.Delete(Log(j.Id)+".steps");}
    public void RollbackTransfer(Job j,string stage,CancellationToken ct)
    {
        if(j.Action!="transfer")throw new IOException("只有尚未接收的再分类分组可以还原。");
        j.RollingBack=true;Save(j);
        foreach(var entry in j.Items){
            ct.ThrowIfCancellationRequested();
            var src=LibraryPaths.Resolve(j.Root,entry.Source,3,3);
            var dest=LibraryPaths.Resolve(stage,entry.Destination,1,1);
            if(!File.Exists(dest)){entry.Check();continue;}
            if(entry.Digest.Length==0||Hash(dest)!=entry.Digest)throw new IOException("暂存文件已变化，请手动检查："+dest);
            if(!File.Exists(src)){
                if(string.Equals(Path.GetPathRoot(src),Path.GetPathRoot(dest),StringComparison.OrdinalIgnoreCase))File.Move(dest,src,false);
                else{
                    var temp=src+"."+j.Id+".restore";
                    if(!File.Exists(temp))File.Copy(dest,temp,false);
                    if(Hash(temp)!=entry.Digest)throw new IOException("还原副本未通过校验："+temp);
                    File.SetLastWriteTimeUtc(temp,new DateTime(entry.Stamp,DateTimeKind.Utc));File.Move(temp,src,false);
                }
            }
            if(Hash(src)!=entry.Digest)throw new IOException("原位置已被其他内容占用："+src);
            if(File.Exists(dest))RemoveVerified(dest,src,entry.Digest);
        }
        if(!Directory.EnumerateFileSystemEntries(stage).Any())Directory.Delete(stage,false);
        Finish(j);
    }
    static string Hash(string path){using var s=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(s));}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,nint security,uint disposition,uint flags,nint template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle,int kind,ref byte info,uint size);

    // Mark the verified source handle for removal while holding the destination against changes.
    static void RemoveVerified(string source,string destination,string digest)
    {
        using var keep=File.Open(destination,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(Convert.ToHexString(SHA256.HashData(keep))!=digest)throw new IOException("目标内容已变化："+destination);
        using var handle=CreateFileW(source,0x80010000,1,0,3,0,0);
        if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),source);
        using var read=new FileStream(handle,FileAccess.Read);
        if(Convert.ToHexString(SHA256.HashData(read))!=digest)throw new IOException("源内容已变化："+source);
        byte remove=1;
        if(!SetFileInformationByHandle(handle,4,ref remove,1))throw new Win32Exception(Marshal.GetLastWin32Error(),source);
    }
    public async Task Execute(Job j,string allowedDestination,Catalog? catalog,CancellationToken ct)
    {
        using var db=Steps(j);
        using var progress=db.CreateCommand();progress.CommandText="CREATE TABLE IF NOT EXISTS progress(source TEXT PRIMARY KEY,phase TEXT,hash TEXT)";progress.ExecuteNonQuery();
        progress.CommandText="INSERT OR REPLACE INTO progress VALUES($s,$p,$h)";
        foreach(var n in new[]{"s","p","h"})progress.Parameters.Add("$"+n,SqliteType.Text);
        if(j.RollingBack)throw new IOException("此交接正在还原，请继续还原。");
        foreach(var entry in j.Items){
            ct.ThrowIfCancellationRequested();if(entry.Phase=="done")continue;
            var src=LibraryPaths.Resolve(j.Root,entry.Source,3,3);
            if(j.Action=="recycle"){
                entry.Check();await Recycler.RecycleAsync(entry,ct);entry.Phase="done";Progress(progress,entry);continue;
            }
            var dest=j.Action=="transfer"?LibraryPaths.Resolve(allowedDestination,entry.Destination,1,1):LibraryPaths.Resolve(j.Root,entry.Destination,3,3);
            if(entry.Phase=="planned"){
                entry.Check();entry.Digest=Hash(src);entry.Phase="prepared";Progress(progress,entry);
            }
            if(entry.Phase=="prepared"){
                bool sameDisk=string.Equals(Path.GetPathRoot(src),Path.GetPathRoot(dest),StringComparison.OrdinalIgnoreCase);
                if(!File.Exists(src)&&File.Exists(dest)&&j.Action!="copy"&&Hash(dest)==entry.Digest){
                    entry.Phase="done";Progress(progress,entry);catalog?.Relocate(src,dest,false);continue;
                }
                entry.Check();
                if(File.Exists(dest))throw new IOException("目标文件已经存在，请保留文件并检查操作记录："+dest);
                if(sameDisk&&j.Action!="copy"){
                    if(Hash(src)!=entry.Digest)throw new IOException("源内容已变化："+src);
                    File.Move(src,dest,false);
                }else{
                    var temp=dest+"."+j.Id+".part";
                    // Reuse a completed temp only after checking its complete digest.
                    if(File.Exists(temp)&&Hash(temp)!=entry.Digest)throw new IOException("存在中断的临时副本，源文件已保留："+temp);
                    if(!File.Exists(temp)){
                        using var from=File.OpenRead(src);using var to=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);from.CopyTo(to);to.Flush(true);
                    }
                    if(Hash(temp)!=entry.Digest)throw new IOException("副本校验失败："+src);
                    File.SetLastWriteTimeUtc(temp,new DateTime(entry.Stamp,DateTimeKind.Utc));File.Move(temp,dest,false);
                }
                entry.Phase="published";Progress(progress,entry);
            }
            if(entry.Phase=="published"){
                if(!File.Exists(dest)||Hash(dest)!=entry.Digest)throw new IOException("目标内容无法验证："+dest);
                if(j.Action!="copy"&&File.Exists(src)){
                    entry.Check();RemoveVerified(src,dest,entry.Digest);
                }
                catalog?.Relocate(src,dest,j.Action=="copy");entry.Phase="done";Progress(progress,entry);
            }
        }
        if(j.Action=="merge"){
            var folder=LibraryPaths.Resolve(j.Root,j.SourceFolder,2,2);
            if(Directory.Exists(folder)&&!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder,false);
        }
        progress.Dispose();db.Close();
        if(j.Action!="transfer")Finish(j);
    }
}