using System.Text.Json;

namespace CarArchive.Core;

public sealed record GalleryViewPreferences(string Layout="grid",string Size="medium",string Sort="name",
    bool GroupByLetter=false,string CatalogColumn="",int CatalogDirection=1)
{
    public GalleryViewPreferences Normalize()=>this with
    {
        Layout=Layout=="list"?"list":"grid",
        Size=Size is "small" or "large"?Size:"medium",
        Sort=Sort is "name_desc" or "recent" or "old" or "size"?Sort:"name",
        CatalogColumn=CatalogColumn is "folder" or "series" or "code" or "phase" or "years" or "worldwideLimit" or "count"?CatalogColumn:"",
        CatalogDirection=CatalogDirection==-1?-1:1
    };

    public static GalleryViewPreferences? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream=File.OpenRead(path);
            return JsonSerializer.Deserialize<GalleryViewPreferences>(stream,StateStore.Json)?.Normalize();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            CrashJournal.Fault("Gallery.ViewSettings.Load",error);
            return null;
        }
    }
}
