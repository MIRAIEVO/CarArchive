using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace CarArchive.Core;

public sealed partial class StateStore
{
    private static void EnsureBrandCatalogWrites(SqliteConnection db,SqliteTransaction? transaction=null)
    {
        using var command=db.CreateCommand();
        command.Transaction=transaction;
        command.CommandText="CREATE TABLE IF NOT EXISTS brand_catalog_writes(id TEXT PRIMARY KEY,json TEXT NOT NULL)";
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<BrandCatalogWrite> PendingBrandCatalogWrites()
    {
        using var db=Open();
        EnsureBrandCatalogWrites(db);
        using var command=db.CreateCommand();
        command.CommandText="SELECT json FROM brand_catalog_writes ORDER BY rowid";
        using var reader=command.ExecuteReader();
        var result=new List<BrandCatalogWrite>();
        while (reader.Read()) result.Add(JsonSerializer.Deserialize<BrandCatalogWrite>(reader.GetString(0),Json)!);
        return result;
    }

    public void CompleteBrandCatalogWrite(string id)
    {
        using var db=Open();
        EnsureBrandCatalogWrites(db);
        using var cmd=db.CreateCommand();
        cmd.CommandText="DELETE FROM brand_catalog_writes WHERE id=$id";
        cmd.Parameters.AddWithValue("$id",id);
        cmd.ExecuteNonQuery();
    }
}
