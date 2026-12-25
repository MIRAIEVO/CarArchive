using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CarArchive.Core;

/// <summary>Bounded recent actions. Clean sessions leave no action log; incomplete sessions become crash reports.</summary>
public sealed class CrashJournal : IDisposable
{
    public static CrashJournal? Current { get; set; }
    public static void Trace(string action,string? group=null,int? count=null)=>Current?.Record(action,group,count);
    public static void Fault(string action,Exception error,string? group=null)=>
        Trace($"{action}:{error.GetType().Name}:0x{error.HResult:X8}",group);
    private sealed record Breadcrumb(DateTimeOffset At,int Thread,string Action,string? Group,int? Count);
    private sealed record InteropFailure(DateTimeOffset At,string Type,string HResult,string[] Frames);
    private sealed record NativeFault(string Module,string ModuleVersion,string ExceptionCode,string Offset);
    private readonly object gate=new();
    private readonly object diskGate=new();
    private readonly Queue<Breadcrumb> actions=new();
    private readonly string directory,pending;
    private readonly Timer timer;
    private readonly int capacity;
    private readonly int uiThread=Environment.CurrentManagedThreadId;
    private InteropFailure? lastInteropFailure;
    private readonly DateTimeOffset startedAt=DateTimeOffset.UtcNow;
    private long uiHeartbeat;
    private int checkpointQueued;
    private long activityVersion;
    private long flushedVersion=-1;
    private bool closed,crashed;
    public CrashJournal(string directory,int capacity=256)
    {
        this.directory=directory;this.capacity=Math.Clamp(capacity,8,1024);pending=Path.Combine(directory,"session-pending.json");
        try
        {
            Directory.CreateDirectory(directory);PruneReports();
            AttachLauncherReports();
            if(File.Exists(pending))
            {
                var previous=File.ReadAllText(pending);
                using var document=JsonDocument.Parse(previous);
                var session=document.RootElement;
                var marker=session.TryGetProperty("StartedProcess",out var pid)&&pid.TryGetInt32(out var number)
                    ?Path.Combine(directory,$"exit-{number}.txt"):null;
                var exitDetails=marker is not null && File.Exists(marker)?File.ReadAllLines(marker):[];
                int? exitCode=int.TryParse(exitDetails.FirstOrDefault(),out var code)?code:null;
                var native=exitDetails.Length==5?new NativeFault(exitDetails[1],exitDetails[2],exitDetails[3],exitDetails[4]):null;
                SaveReport("UnexpectedExit",null,previous,exitCode,native);
                if(marker is not null && File.Exists(marker))File.Delete(marker);
                File.Delete(pending);
            }
        } catch { /* Diagnostics must never prevent startup. */ }
        Record("Application.Start");Flush();
        timer=new(_=>Flush(),null,1000,1000);
    }
    public void Record(string action,string? group=null,int? count=null)
    {
        lock(gate)
        {
            if(closed) return;
            if(actions.Count==capacity) actions.Dequeue();
            actions.Enqueue(new(DateTimeOffset.Now,Environment.CurrentManagedThreadId,action[..Math.Min(action.Length,160)],group,count));
            activityVersion++;
        }
        // Preserve sub-second native failures without doing file I/O on the dispatcher.
        if ((action.StartsWith("Preview.Zoom",StringComparison.Ordinal) || action.StartsWith("Preview.Native",StringComparison.Ordinal)
             || action.StartsWith("Suggestions.",StringComparison.Ordinal) || action.StartsWith("Clipboard.",StringComparison.Ordinal)
             || action=="Photos.Split") && Interlocked.Exchange(ref checkpointQueued,1)==0)
            _=CheckpointAsync();
    }
    private async Task CheckpointAsync()
    {
        await Task.Delay(75).ConfigureAwait(false);
        Interlocked.Exchange(ref checkpointQueued,0);
        Flush();
    }
    public void PulseUi()=>Interlocked.Exchange(ref uiHeartbeat,DateTimeOffset.UtcNow.UtcTicks);
    public void ObserveInteropFailure(Exception error)
    {
        if(Environment.CurrentManagedThreadId!=uiThread || error is not COMException)return;
        var frames=new StackTrace(error,false).GetFrames().Take(12).Select(frame=>frame.GetMethod())
            .Where(method=>method is not null).Select(method=>$"{method!.DeclaringType?.FullName}.{method.Name}").ToArray();
        if(!frames.Any(frame=>frame.StartsWith("CarArchive.",StringComparison.Ordinal) ||
                              frame.StartsWith("Microsoft.UI.Xaml.",StringComparison.Ordinal)))return;
        lock(gate)
        {
            if(closed || crashed)return;
            lastInteropFailure=new(DateTimeOffset.UtcNow,error.GetType().Name,$"0x{error.HResult:X8}",frames);
            activityVersion++;
        }
    }
    public void Flush()
    {
        lock(diskGate)
        {
            try
            {
                long version;
                lock(gate) {if(closed || crashed)return;version=activityVersion;}
                if(flushedVersion==version && File.Exists(pending) && DateTime.UtcNow-File.GetLastWriteTimeUtc(pending)<TimeSpan.FromSeconds(5))return;
                NamingGuideStore.WriteAtomic(pending,Snapshot(),false);flushedVersion=version;
            }
            catch { }
        }
    }
    public void Capture(string origin,Exception error)
    {
        lock(diskGate)
        {
            lock(gate)
            {
                if(closed || crashed)return;
                crashed=true;Record("Crash."+origin);
            }
            try
            {
                SaveReport(origin,error,Snapshot());
                if(File.Exists(pending)) File.Delete(pending);
            } catch { }
        }
    }
    private string Snapshot()
    {
        Breadcrumb[] recent;
        InteropFailure? interop;
        lock(gate){recent=actions.ToArray();interop=lastInteropFailure;}
        using var process=Process.GetCurrentProcess();
        var pulse=Interlocked.Read(ref uiHeartbeat);
        var now=DateTimeOffset.UtcNow;
        var heartbeat=pulse==0?(DateTimeOffset?)null:new DateTimeOffset(pulse,TimeSpan.Zero);
        return JsonSerializer.Serialize(new { Version=5,StartedProcess=Environment.ProcessId,StartedAt=startedAt,
            CheckpointAt=now,LastUiHeartbeat=heartbeat,UiHeartbeatAgeMs=(now-heartbeat)?.TotalMilliseconds,UiThread=uiThread,
            AppVersion=System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(),OS=Environment.OSVersion.VersionString,
            Runtime=Environment.Version.ToString(),MemoryBytes=process.WorkingSet64,PrivateBytes=process.PrivateMemorySize64,
            ManagedBytes=GC.GetTotalMemory(false),Handles=process.HandleCount,
            LastActionAgeMs=recent.Length==0?(double?)null:(now-recent[^1].At).TotalMilliseconds,
            LastObservedUiInteropFailure=interop,RecentActions=recent },StateStore.Json);
    }
    private void AttachLauncherReports()
    {
        foreach (var path in Directory.EnumerateFiles(directory,"crash-*.json"))
        {
            try
            {
                var report=JsonNode.Parse(File.ReadAllText(path))?.AsObject();
                if (report is null || report["ExitCode"] is not null ||
                    report["Session"]?["StartedProcess"]?.GetValue<int>() is not { } pid) continue;
                var marker=Path.Combine(directory,$"exit-{pid}.txt");
                if (!File.Exists(marker) || File.GetLastWriteTimeUtc(marker)<File.GetCreationTimeUtc(path).AddSeconds(-2)) continue;
                var details=File.ReadAllLines(marker);
                if (!int.TryParse(details.FirstOrDefault(),out var exitCode)) continue;
                report["ExitCode"]=exitCode;
                report["ExitCodeHex"]=$"0x{exitCode:X8}";
                if (details.Length==5)
                    report["WindowsFault"]=JsonSerializer.SerializeToNode(new NativeFault(details[1],details[2],details[3],details[4]));
                NamingGuideStore.WriteAtomic(path,report.ToJsonString(new JsonSerializerOptions(StateStore.Json) {WriteIndented=true}),false);
                File.Delete(marker);
            }
            catch (Exception) { /* Keep the original report if launcher data is unavailable. */ }
        }
    }
    private void SaveReport(string reason,Exception? error,string recent,int? exitCode=null,NativeFault? native=null)
    {
        var exception=error is null?null:Regex.Replace(error.ToString(),@"AIza[\w-]{20,}|sk-[\w-]{12,}|(?i:(?:api[_ -]?key|authorization)\s*[=:]\s*(?:bearer\s+)?)[^\s,;]+","[redacted]");
        if(exception?.Length>24000) exception=exception[..24000];
        var path=Path.Combine(directory,"crash-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N")[..6]+".json");
        NamingGuideStore.WriteAtomic(path,JsonSerializer.Serialize(new { At=DateTimeOffset.Now,Reason=reason,Exception=exception,
            ErrorType=error?.GetType().FullName,HResult=error is null?null:$"0x{error.HResult:X8}",ExitCode=exitCode,
            ExitCodeHex=exitCode is null?null:$"0x{exitCode:X8}",WindowsFault=native,Session=JsonSerializer.Deserialize<JsonElement>(recent) },
            new JsonSerializerOptions(StateStore.Json) { WriteIndented=true }),false);
        PruneReports();
    }
    public int ClearReports()
    {
        lock(diskGate)
        {
            var count=0;
            foreach(var file in Directory.EnumerateFiles(directory,"crash-*.json")) {File.Delete(file);count++;}
            return count;
        }
    }
    private void PruneReports() {foreach(var old in Directory.EnumerateFiles(directory,"crash-*.json").OrderByDescending(File.GetLastWriteTimeUtc).Skip(10)) File.Delete(old);}
    public void Complete()
    {
        lock(diskGate)
        {
            lock(gate){if(closed)return;closed=true;}timer.Dispose();
            try { if(File.Exists(pending)) File.Delete(pending); } catch { }
        }
    }
    public void Dispose()
    {
        // A caller must explicitly mark a clean exit. Disposing an unfinished session keeps its checkpoint.
        lock(diskGate) { Flush();lock(gate)closed=true;timer.Dispose(); }
    }
}
