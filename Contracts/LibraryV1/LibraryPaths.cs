using System.Security.Cryptography;
using System.Text;

namespace ArchiveBrowser;

public static class LibraryPaths
{
    public static readonly HashSet<string> Photos = new(".jpg .jpeg .png .webp .heic .heif .dng".Split(), StringComparer.OrdinalIgnoreCase);
    public static readonly HashSet<string> Videos = new(".mp4 .mov .m4v .avi .mkv .wmv .webm .mts .m2ts .3gp".Split(), StringComparer.OrdinalIgnoreCase);
    public static bool Media(string path) => Photos.Contains(Path.GetExtension(path)) || Videos.Contains(Path.GetExtension(path));
    public static string Key(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToUpperInvariant())));
    public static string Canonical(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    public static bool Same(string a,string b) => Canonical(a).Equals(Canonical(b),StringComparison.OrdinalIgnoreCase);
    public static string Child(string root,string part)
    {
        if (string.IsNullOrWhiteSpace(part) || part is "." or ".." || Path.GetFileName(part)!=part ||
            part.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || part.EndsWith('.') || part.EndsWith(' ') ||
            System.Text.RegularExpressions.Regex.IsMatch(part,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new IOException("名称含有 Windows 保留字符或设备名。");
        return Path.Combine(root,part);
    }
    public static string Resolve(string root,string path,int minDepth,int maxDepth)
    {
        root=Canonical(root);
        var full=Canonical(Path.Combine(root,path));
        var rel=Path.GetRelativePath(root,full);
        var parts=rel.Split(Path.DirectorySeparatorChar);
        if(Path.IsPathRooted(rel)||parts.Length<minDepth||parts.Length>maxDepth)throw new IOException("路径不在允许的图库层级。");
        var current=root;
        NoLink(current);
        foreach(var part in parts){current=Child(current,part);NoLink(current);}
        return current;
    }
    public static void NoLink(string path)
    {
        try{if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException("请使用实际文件夹，不能通过链接修改文件。");}
        catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
    }
    public static string Unique(string path,ISet<string> reserved)
    {
        var value=path;
        for(int i=2;File.Exists(value)||Directory.Exists(value)||!reserved.Add(value);i++)
            value=Path.Combine(Path.GetDirectoryName(path)!,Path.GetFileNameWithoutExtension(path)+" ("+i+")"+Path.GetExtension(path));
        return value;
    }
    public static void WriteJson<T>(string path,T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){System.Text.Json.JsonSerializer.Serialize(f,value);f.Flush(true);}File.Move(temp,path,true);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
public static class RootWriter
{
    // Keep mutex ownership on one worker even when its caller awaits on another thread.
    public static async Task<IDisposable> EnterAsync(string root,CancellationToken token=default)
    {
        var ready=new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
        var name=@"Local\CarArchive.Library."+LibraryPaths.Key(LibraryPaths.Canonical(root));
        var release=new ManualResetEvent(false);
        var thread=new Thread(()=>{
            using(release){
                try{
                    using var mutex=new Mutex(false,name);
                    try{while(!mutex.WaitOne(200))token.ThrowIfCancellationRequested();}
                    catch(AbandonedMutexException){}
                    try{token.ThrowIfCancellationRequested();ready.SetResult(new Lease(release));release.WaitOne();}
                    finally{mutex.ReleaseMutex();}
                }catch(Exception ex){ready.TrySetException(ex);}
            }
        }) {IsBackground=true,Name="CarArchive library writer"};
        thread.Start();return await ready.Task.ConfigureAwait(false);
    }
    private sealed class Lease(ManualResetEvent signal):IDisposable{int closed;public void Dispose(){if(Interlocked.Exchange(ref closed,1)==0)signal.Set();}}
}