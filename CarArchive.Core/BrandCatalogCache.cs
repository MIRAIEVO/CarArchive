using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace CarArchive.Core;

public sealed class BrandCatalogCache(string dataDirectory)
{
    public const int Capacity=10;
    private readonly string file=Path.Combine(dataDirectory,"brand-catalog-cache.db");

    public IReadOnlyList<BrandModelRow>? Get(string path,string revision)
    {
        if (!File.Exists(file)) return null;
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="UPDATE brand_catalog SET touched=$now WHERE path=$path AND revision=$rev RETURNING rows";
        cmd.Parameters.AddWithValue("$path",Key(path));
        cmd.Parameters.AddWithValue("$rev",revision);
        cmd.Parameters.AddWithValue("$now",DateTime.UtcNow.Ticks);
        return cmd.ExecuteScalar() is string json?JsonSerializer.Deserialize<BrandModelRow[]>(json,StateStore.Json):null;
    }

    public void Put(string path,string revision,IReadOnlyList<BrandModelRow> rows)
    {
        using var db=Open();
        using var transaction=db.BeginTransaction();
        using var cmd=db.CreateCommand();
        cmd.Transaction=transaction;
        cmd.CommandText="""
            INSERT INTO brand_catalog(path,revision,rows,touched) VALUES($path,$rev,$rows,$now)
            ON CONFLICT(path) DO UPDATE SET revision=excluded.revision,rows=excluded.rows,touched=excluded.touched;
            DELETE FROM brand_catalog WHERE path IN
                (SELECT path FROM brand_catalog ORDER BY touched DESC,path LIMIT -1 OFFSET $capacity);
            """;
        cmd.Parameters.AddWithValue("$path",Key(path));
        cmd.Parameters.AddWithValue("$rev",revision);
        cmd.Parameters.AddWithValue("$rows",JsonSerializer.Serialize(rows,StateStore.Json));
        cmd.Parameters.AddWithValue("$now",DateTime.UtcNow.Ticks);
        cmd.Parameters.AddWithValue("$capacity",Capacity);
        cmd.ExecuteNonQuery();
        transaction.Commit();
    }

    public void Invalidate(string path)
    {
        if (!File.Exists(file)) return;
        using var db=Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="DELETE FROM brand_catalog WHERE path=$path";
        cmd.Parameters.AddWithValue("$path",Key(path));
        cmd.ExecuteNonQuery();
    }

    private static string Key(string path)=>Path.GetFullPath(path).ToUpperInvariant();

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var db=new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=file }.ToString());
        try
        {
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="CREATE TABLE IF NOT EXISTS brand_catalog(path TEXT PRIMARY KEY,revision TEXT NOT NULL,rows TEXT NOT NULL,touched INTEGER NOT NULL)";
            cmd.ExecuteNonQuery();
            return db;
        }
        catch {db.Dispose();throw;}
    }
}
