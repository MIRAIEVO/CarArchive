using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace CarArchive.Core;

/// <summary>Imports only the gallery preference key from an older WebView2 write log.</summary>
internal static class LegacyGalleryView
{
    private static readonly byte[] Key=Encoding.UTF8.GetBytes("_https://gallery.cararchive.invalid\0\u0001cararchive-gallery-view");

    public static GalleryViewPreferences? Read(string source,CancellationToken ct)
    {
        var directory=Path.Combine(source,"webview","EBWebView","Default","Local Storage","leveldb");
        if (!Directory.Exists(directory)) return null;
        GalleryViewPreferences? result=null;
        ulong latest=0;
        try
        {
            for (var parent=new DirectoryInfo(directory);parent is not null;parent=parent.Parent)
                if (parent.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            foreach (var file in Directory.EnumerateFiles(directory,"*.log"))
            {
                ct.ThrowIfCancellationRequested();
                var info=new FileInfo(file);
                if (info.Length>16*1024*1024 || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var bytes=File.ReadAllBytes(file);
                using var fragmented=new MemoryStream();
                for (var offset=0;offset+7<=bytes.Length;)
                {
                    var blockEnd=Math.Min(bytes.Length,(offset/32768+1)*32768);
                    if (blockEnd-offset<7) {offset=blockEnd;continue;}
                    var length=BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset+4));
                    var type=bytes[offset+6];
                    offset+=7;
                    if (length==0 || offset+length>blockEnd) {offset=blockEnd;continue;}
                    var fragment=bytes.AsSpan(offset,length);
                    offset+=length;
                    if (type==1) ReadBatch(fragment,ref latest,ref result);
                    else if (type is >=2 and <=4)
                    {
                        if (type==2) {fragmented.SetLength(0);fragmented.Position=0;}
                        fragmented.Write(fragment);
                        if (type==4) ReadBatch(fragmented.GetBuffer().AsSpan(0,(int)fragmented.Length),ref latest,ref result);
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) {CrashJournal.Fault("Gallery.LegacyView",error);}
        return result;
    }

    private static void ReadBatch(ReadOnlySpan<byte> batch,ref ulong latest,ref GalleryViewPreferences? result)
    {
        if (batch.Length<12) return;
        var sequence=BinaryPrimitives.ReadUInt64LittleEndian(batch);
        var count=BinaryPrimitives.ReadUInt32LittleEndian(batch[8..]);
        batch=batch[12..];
        for (var index=0u;index<count && batch.Length>0;index++)
        {
            var type=batch[0];batch=batch[1..];
            if (type>1 || !Take(ref batch,out var key)) return;
            ReadOnlySpan<byte> value=[];
            if (type==1 && !Take(ref batch,out value)) return;
            if (!key.SequenceEqual(Key) || sequence+index<latest) continue;
            if (type==0) {latest=sequence+index;result=null;continue;}
            if (value.Length<2 || value[0] is not (0 or 1)) continue;
            try
            {
                var text=(value[0]==1?Encoding.Latin1:Encoding.Unicode).GetString(value[1..]);
                var decoded=JsonSerializer.Deserialize<GalleryViewPreferences>(text,StateStore.Json);
                if (decoded is not null) {latest=sequence+index;result=decoded.Normalize();}
            }
            catch (JsonException) { }
        }
    }

    private static bool Take(scoped ref ReadOnlySpan<byte> source,out ReadOnlySpan<byte> value)
    {
        value=[];
        uint size=0;
        for (var shift=0;shift<=28 && source.Length>0;shift+=7)
        {
            var part=source[0];source=source[1..];
            if (shift==28 && part>15) return false;
            size|=(uint)(part&127)<<shift;
            if ((part&128)!=0) continue;
            if (size>(uint)source.Length) return false;
            value=source[..(int)size];source=source[(int)size..];return true;
        }
        return false;
    }
}
