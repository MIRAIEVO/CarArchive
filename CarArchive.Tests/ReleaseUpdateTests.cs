using CarArchive.Core;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

internal static class ReleaseUpdateTests
{
    public static void Register(Action<string,Func<Task>> test)
    {
        test("Updates ignore equal and older releases and select the newer portable ZIP",async ()=>
        {
            using var client=new HttpClient(new Releases());
            var updates=new ReleaseUpdateService(client);
            Require(await updates.CheckAsync(new Version(1,4,3,0),default) is null);
            Require(await updates.CheckAsync(new Version(1,5),default) is null);
            var found=await updates.CheckAsync(new Version(1,4,2),default);
            Require(found?.Version==new Version(1,4,3) && found.FileName==Releases.Name);
        });
        test("Startup compares releases without relying on downloadable assets",async ()=>
        {
            using var client=new HttpClient(new ReleaseMetadata());
            var updates=new ReleaseUpdateService(client);
            Require(await updates.CheckLatestVersionAsync(new Version(2,0,1),default)==new Version(2,0,2));
            Require(await updates.CheckLatestVersionAsync(new Version(2,0,2,0),default) is null);
            Require(await updates.CheckLatestVersionAsync(new Version(3,0),default) is null);
            Require(ReleaseUpdateService.LatestReleasePage.AbsoluteUri=="https://github.com/MIRAIEVO/CarArchive/releases/latest");
        });
        test("Updates validate SHA-256, preserve existing copies and clean failed downloads",async ()=>
        {
            using var client=new HttpClient(new Releases());
            var updates=new ReleaseUpdateService(client);
            var update=(await updates.CheckAsync(new Version(1,4,2),default))!;
            var folder=Directory.CreateTempSubdirectory("CarArchive-update-test-").FullName;
            try
            {
                var original=Path.Combine(folder,Releases.Name);
                await File.WriteAllTextAsync(original,"existing");
                var downloaded=await updates.DownloadAsync(update,folder,null,default);
                Require(downloaded!=original && (await File.ReadAllBytesAsync(downloaded)).SequenceEqual(Releases.Bytes));
                Require(await File.ReadAllTextAsync(original)=="existing");
                try
                {
                    await updates.DownloadAsync(update with{Sha256=new string('0',64)},folder,null,default);
                    throw new Exception("Corrupt update was accepted");
                }
                catch(InvalidDataException){}
                Require(Directory.GetFiles(folder).Length==2 && !Directory.GetFiles(folder,"*.partial").Any());
            }
            finally
            {
                if(Path.GetFileName(folder).StartsWith("CarArchive-update-test-",StringComparison.Ordinal) &&
                    Path.GetDirectoryName(folder)==Path.TrimEndingDirectorySeparator(Path.GetTempPath()))
                    Directory.Delete(folder,true);
            }
        });
    }

    private static void Require(bool condition){if(!condition)throw new Exception("Update assertion failed");}

    private sealed class ReleaseMetadata : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            Require(request.RequestUri?.AbsoluteUri=="https://api.github.com/repos/MIRAIEVO/CarArchive/releases/latest");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {Content=new StringContent("""{"tag_name":"v2.0.2","draft":false,"prerelease":false}""")});
        }
    }

    private sealed class Releases : HttpMessageHandler
    {
        internal const string Name="CarArchive-1.4.3-windows-x64.zip";
        internal static readonly byte[] Bytes=[12,34,56,78];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            HttpContent content=request.RequestUri?.Host=="api.github.com"
                ?new StringContent(JsonSerializer.Serialize(new
                {
                    tag_name="v1.4.3",draft=false,prerelease=false,
                    assets=new[]{new{name=Name,size=Bytes.Length,
                        browser_download_url="https://github.com/MIRAIEVO/CarArchive/releases/download/v1.4.3/"+Name,
                        digest="sha256:"+Convert.ToHexString(SHA256.HashData(Bytes))}}
                }))
                :new ByteArrayContent(Bytes);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=content});
        }
    }
}
