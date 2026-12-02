using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
namespace ArchiveBrowser;

internal static class Pairing
{
    public static string Pipe(string program)=>"CarArchive2-"+LibraryPaths.Key(LibraryPaths.Canonical(program))[..32];
    public static async Task<string> Request(string program,string command,string root,string id,string[] names,bool launch,CancellationToken ct)
    {
        if(!File.Exists(Path.Combine(program,"CarArchive.exe")))throw new IOException("请先配对 CarArchive 2.0 的 Program 文件夹。");
        using var pipe=new NamedPipeClientStream(".",Pipe(program),PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        try{await pipe.ConnectAsync(400,ct);}catch(TimeoutException)when(launch){
            Process.Start(new ProcessStartInfo(Path.Combine(program,"CarArchive.exe")){UseShellExecute=true,WorkingDirectory=program});
            await pipe.ConnectAsync(30000,ct);
        }
        using var wr=new StreamWriter(pipe,new UTF8Encoding(false),leaveOpen:true){AutoFlush=true};
        using var rd=new StreamReader(pipe,Encoding.UTF8,leaveOpen:true);
        await wr.WriteLineAsync(JsonSerializer.Serialize(new{version=1,command,root,id,names}));
        var reply=await rd.ReadLineAsync(ct)??throw new IOException("分类程序已断开，请在操作记录中继续。");
        using var doc=JsonDocument.Parse(reply);var result=doc.RootElement;
        if(result.TryGetProperty("error",out var err))throw new IOException(err.GetString());
        return result.GetProperty("value").GetString()!;
    }
}