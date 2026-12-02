using System;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using System.Xml;

internal static class Launcher
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var program=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Program","CarArchive.exe");
            if(!File.Exists(program)) throw new FileNotFoundException("请先完整解压便携包，保留 Program 子目录。",program);
            var arguments=new StringBuilder();
            foreach(var arg in args) { if(arguments.Length>0) arguments.Append(' ');arguments.Append(Quote(arg)); }
            var launchedAt=DateTime.UtcNow;
            using(var child=Process.Start(new ProcessStartInfo(program,arguments.ToString()) { WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory,UseShellExecute=true }))
            {
                if(child==null)return 1;
                child.WaitForExit();
                if(child.ExitCode!=0)RecordExit(child,launchedAt);
            }
            return 0;
        }
        catch(Exception error) { MessageBox.Show(error.Message,"CarArchive",MessageBoxButtons.OK,MessageBoxIcon.Error);return 1; }
    }
    private static void RecordExit(Process child,DateTime launchedAt)
    {
        try
        {
            var data=Environment.GetEnvironmentVariable("CARARCHIVE_DATA_DIR");
            if(string.IsNullOrWhiteSpace(data))data=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Data");
            var directory=Path.Combine(data,"crashes");
            if(!Directory.Exists(directory))return;
            var path=Path.Combine(directory,"exit-"+child.Id+".txt");
            var code=child.ExitCode.ToString(CultureInfo.InvariantCulture);
            var fault=QueryNativeFault(child.Id,launchedAt);
            File.WriteAllText(path,fault==null?code:code+"\n"+string.Join("\n",fault));
            foreach(var file in new DirectoryInfo(directory).GetFiles("exit-*.txt"))
                if(file.LastWriteTimeUtc<DateTime.UtcNow.AddDays(-7))file.Delete();
        }
        catch { }
    }
    private static string[] QueryNativeFault(int processId,DateTime launchedAt)
    {
        try
        {
            const string queryText="*[System[Provider[@Name='Application Error'] and EventID=1000 and TimeCreated[timediff(@SystemTime)<=300000]] and EventData[Data[@Name='AppName']='CarArchive.exe']]";
            var query=new EventLogQuery("Application",PathType.LogName,queryText) {ReverseDirection=true};
            using(var reader=new EventLogReader(query))
            {
                for(var attempt=0;attempt<16;attempt++)
                using(var entry=reader.ReadEvent())
                {
                    if(entry==null || !entry.TimeCreated.HasValue || entry.TimeCreated.Value.ToUniversalTime()<launchedAt)return null;
                    var eventXml=new XmlDocument();
                    eventXml.LoadXml(entry.ToXml());
                    var id=EventValue(eventXml,"ProcessId");
                    int pid;
                    if(!id.StartsWith("0x",StringComparison.OrdinalIgnoreCase)||
                       !int.TryParse(id.Substring(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out pid) || pid!=processId)continue;
                    return new[]{EventValue(eventXml,"ModuleName"),EventValue(eventXml,"ModuleVersion"),EventValue(eventXml,"ExceptionCode"),EventValue(eventXml,"FaultingOffset")};
                }
            }
        }
        catch { }
        return null;
    }
    private static string EventValue(XmlDocument document,string name)
    {
        var node=document.SelectSingleNode("//*[local-name()='EventData']/*[local-name()='Data'][@Name='"+name+"']");
        return node==null?"":node.InnerText;
    }
    private static string Quote(string text)
    {
        var result=new StringBuilder("\"");var slashes=0;
        foreach(var c in text)
        {
            if(c=='\\') { slashes++;continue; }
            result.Append('\\',c=='"'?slashes*2+1:slashes);result.Append(c);slashes=0;
        }
        result.Append('\\',slashes*2);return result.Append('"').ToString();
    }
}
