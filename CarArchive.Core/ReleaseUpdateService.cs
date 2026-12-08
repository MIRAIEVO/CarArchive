using System.Security.Cryptography;
using System.Text.Json;

namespace CarArchive.Core;

public sealed record ReleaseUpdate(Version Version,string FileName,Uri DownloadUrl,long Size,string Sha256);

public sealed class ReleaseUpdateService(HttpClient client)
{
    private const string ReleaseApi="https://api.github.com/repos/MIRAIEVO/CarArchive/releases/latest";
    public static Uri LatestReleasePage { get; }=new("https://github.com/MIRAIEVO/CarArchive/releases/latest");
    private const string Downloads="https://github.com/MIRAIEVO/CarArchive/releases/download/";

    public async Task<ReleaseUpdate?> CheckAsync(Version installed,CancellationToken ct)
    {
        using var data=await ReadLatestReleaseAsync(installed,ct).ConfigureAwait(false);
        var release=data.RootElement;
        if(NewerRelease(release,installed) is not { } update)return null;
        var (version,tag)=update;
        var number=tag.TrimStart('v','V');
        var name=$"CarArchive-{number}-windows-x64.zip";
        var assets=release.GetProperty("assets").EnumerateArray().ToArray();
        var asset=assets.FirstOrDefault(value=>value.GetProperty("name").GetString()==name);
        if(asset.ValueKind==JsonValueKind.Undefined)throw new InvalidDataException("新版暂未提供 Windows x64 便携包。");
        Uri OfficialAsset(JsonElement value,string file)
        {
            var expected=new Uri(Downloads+tag+"/"+file);
            if(value.GetProperty("browser_download_url").GetString()!=expected.AbsoluteUri)
                throw new InvalidDataException("新版下载地址与官方发布包不匹配。");
            return expected;
        }
        var download=OfficialAsset(asset,name);
        var size=asset.GetProperty("size").GetInt64();
        if(size<=0)throw new InvalidDataException("新版便携包的大小无效。");
        var digest=asset.TryGetProperty("digest",out var value)?value.GetString():null;
        var hash=digest?.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase)==true?digest[7..]:"";
        if(hash.Length==0)
        {
            var checksum=assets.FirstOrDefault(item=>item.GetProperty("name").GetString()==name+".sha256");
            if(checksum.ValueKind==JsonValueKind.Undefined)throw new InvalidDataException("新版未提供 SHA-256 校验值。");
            var content=await client.GetStringAsync(OfficialAsset(checksum,name+".sha256"),ct).ConfigureAwait(false);
            hash=content.Trim().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??"";
        }
        if(hash.Length!=64 || !hash.All(Uri.IsHexDigit))throw new InvalidDataException("新版的 SHA-256 校验值无效。");
        return new(version,name,download,size,hash);
    }

    public async Task<string> DownloadAsync(ReleaseUpdate release,string folder,IProgress<double>? progress,CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var temporary=Path.Combine(folder,$".CarArchive-{Guid.NewGuid():N}.partial");
        try
        {
            using var response=await client.GetAsync(release.DownloadUrl,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var source=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer=new byte[128*1024];
            long received=0;
            var previous=-1;
            await using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,buffer.Length,true))
            {
                int read;
                while((read=await source.ReadAsync(buffer.AsMemory(),ct).ConfigureAwait(false))!=0)
                {
                    received+=read;
                    if(received>release.Size)throw new InvalidDataException("下载大小与官方发布包不符。");
                    hash.AppendData(buffer,0,read);
                    await output.WriteAsync(buffer.AsMemory(0,read),ct).ConfigureAwait(false);
                    var percent=(int)(100.0*received/release.Size);
                    if(percent!=previous){previous=percent;progress?.Report(percent);}
                }
            }
            if(received!=release.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("便携包校验失败，请重试。");
            ct.ThrowIfCancellationRequested();
            for(var copy=1;;copy++)
            {
                var name=copy==1?release.FileName:$"{Path.GetFileNameWithoutExtension(release.FileName)} ({copy}).zip";
                var path=Path.Combine(folder,name);
                try{File.Move(temporary,path);return path;}
                catch(IOException) when(File.Exists(path)){}
            }
        }
        finally {if(File.Exists(temporary))File.Delete(temporary);}
    }

    public async Task<Version?> CheckLatestVersionAsync(Version installed,CancellationToken ct)
    {
        using var data=await ReadLatestReleaseAsync(installed,ct).ConfigureAwait(false);
        return NewerRelease(data.RootElement,installed)?.Version;
    }

    private async Task<JsonDocument> ReadLatestReleaseAsync(Version installed,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,ReleaseApi);
        request.Headers.UserAgent.ParseAdd("CarArchive/"+installed.ToString());
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response=await client.SendAsync(request,ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    private static (Version Version,string Tag)? NewerRelease(JsonElement release,Version installed)
    {
        if(release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())return null;
        var tag=release.GetProperty("tag_name").GetString()??"";
        if(!Version.TryParse(tag.TrimStart('v','V'),out var version))
            throw new InvalidDataException("无法识别正式版的版本号。");
        return Normalize(version)>Normalize(installed)?(version,tag):null;
    }

    private static Version Normalize(Version value)=>new(value.Major,value.Minor,Math.Max(value.Build,0),Math.Max(value.Revision,0));
}
