using Microsoft.Data.Sqlite;
using System.Text.Json;
using Windows.Storage;
using FileAttributes=System.IO.FileAttributes;

namespace ArchiveBrowser;
public sealed class Catalog
{
    readonly string root, connection;
    public volatile string Status="正在打开索引";
    public int Revision;
    static readonly EnumerationOptions Options=new(){IgnoreInaccessible=false,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System};
    public Catalog(string root,string data)
    {
        this.root=root;
        connection=new SqliteConnectionStringBuilder{DataSource=Path.Combine(data,"library-"+LibraryPaths.Key(root)+".sqlite"),DefaultTimeout=15}.ToString();
        using var db=Open();Exec(db,@"PRAGMA journal_mode=WAL;
CREATE TABLE IF NOT EXISTS folders(brand TEXT,model TEXT,PRIMARY KEY(brand,model));
CREATE TABLE IF NOT EXISTS media(path TEXT PRIMARY KEY COLLATE NOCASE,brand TEXT,model TEXT,name TEXT,ext TEXT,kind TEXT,size INTEGER,mtime INTEGER,date TEXT,place TEXT DEFAULT '',manual TEXT DEFAULT '',ready INTEGER DEFAULT 0);
CREATE INDEX IF NOT EXISTS scope ON media(brand,model,date);
CREATE INDEX IF NOT EXISTS date_index ON media(date);
CREATE INDEX IF NOT EXISTS needs_metadata ON media(ready);");
        using var migration=db.BeginTransaction();
        using var schema=db.CreateCommand();schema.CommandText="SELECT count(*) FROM pragma_table_info('media') WHERE name='capture_ticks'";
        if((long)schema.ExecuteScalar()! == 0)
            Exec(db,"ALTER TABLE media ADD COLUMN capture_ticks INTEGER NOT NULL DEFAULT 0; UPDATE media SET ready=0 WHERE kind='photo';");
        Exec(db,"CREATE INDEX IF NOT EXISTS model_cover ON media(brand,model,coalesce(nullif(capture_ticks,0),mtime) DESC,mtime DESC) WHERE kind='photo'");
        migration.Commit();
    }
    SqliteConnection Open(){var db=new SqliteConnection(connection);db.Open();return db;}
    static void Exec(SqliteConnection db,string query){using var c=db.CreateCommand();c.CommandText=query;c.ExecuteNonQuery();}
    public SortedDictionary<string,List<string>> Folders()
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT brand,model FROM folders ORDER BY brand COLLATE NOCASE,model COLLATE NOCASE";
        var groups=new SortedDictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);using var r=c.ExecuteReader();
        while(r.Read()){var b=r.GetString(0);if(!groups.TryGetValue(b,out var models))groups[b]=models=[];if(r.GetString(1)!="")models.Add(r.GetString(1));}
        return groups;
    }
    public bool MatchesModelFolders(string brand,IEnumerable<string> folders)
    {
        using var db=Open();
        using var query=db.CreateCommand();
        query.CommandText="SELECT model FROM folders WHERE brand=$brand AND model<>''";
        query.Parameters.AddWithValue("$brand",brand);
        using var reader=query.ExecuteReader();
        var indexed=new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read()) indexed.Add(reader.GetString(0));
        return indexed.SetEquals(folders);
    }
    public Dictionary<string,object> Covers(string brand)
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText=@"WITH ranked AS (
    SELECT model,path,coalesce(nullif(capture_ticks,0),mtime) AS stamp,
    row_number() OVER(PARTITION BY model ORDER BY coalesce(nullif(capture_ticks,0),mtime) DESC,mtime DESC,path COLLATE NOCASE,path) AS rank
    FROM media WHERE brand=$brand AND kind='photo'
), totals AS (SELECT model,count(*) AS count FROM media WHERE brand=$brand GROUP BY model)
SELECT totals.model,ranked.path,ranked.stamp,totals.count FROM totals
LEFT JOIN ranked ON totals.model=ranked.model AND ranked.rank=1";
        c.Parameters.AddWithValue("$brand",brand);
        using var reader=c.ExecuteReader();var result=new Dictionary<string,object>(StringComparer.OrdinalIgnoreCase);
        while(reader.Read()){
            var ticks=reader.IsDBNull(2)?0:reader.GetInt64(2);
            result[reader.GetString(0)]=new{path=reader.IsDBNull(1)?"":reader.GetString(1),stamp=ticks==0?"":new DateTime(ticks,DateTimeKind.Utc).ToString("O"),count=reader.GetInt64(3)};
        }
        return result;
    }
    public async Task ScanAsync(CancellationToken ct)
    {
        try{
            Status="正在读取品牌和车型";var folders=new List<(string Brand,string Model,string Path)>();
            foreach(var b in Directory.EnumerateDirectories(root,"*",Options)){
                ct.ThrowIfCancellationRequested();var brand=Path.GetFileName(b);folders.Add((brand,"",b));
                foreach(var m in Directory.EnumerateDirectories(b,"*",Options))folders.Add((brand,Path.GetFileName(m),m));
            }
            using var db=Open();
            using(var tx=db.BeginTransaction()){
                Exec(db,"DELETE FROM folders");using var c=db.CreateCommand();c.CommandText="INSERT INTO folders VALUES($b,$m)";
                c.Parameters.Add("$b",SqliteType.Text);c.Parameters.Add("$m",SqliteType.Text);
                foreach(var f in folders){c.Parameters[0].Value=f.Brand;c.Parameters[1].Value=f.Model;c.ExecuteNonQuery();}tx.Commit();
            }
            Interlocked.Increment(ref Revision);
            Status="正在索引媒体";Exec(db,"DROP TABLE IF EXISTS temp.seen; CREATE TEMP TABLE seen(path TEXT PRIMARY KEY COLLATE NOCASE)");
            using(var tx=db.BeginTransaction()){
                using var c=db.CreateCommand();c.CommandText=@"INSERT INTO media(path,brand,model,name,ext,kind,size,mtime,date) VALUES($p,$b,$m,$n,$e,$k,$s,$t,$d)
ON CONFLICT(path) DO UPDATE SET size=excluded.size,mtime=excluded.mtime,date=excluded.date,place='',capture_ticks=0,ready=0 WHERE media.size!=excluded.size OR media.mtime!=excluded.mtime;";
                foreach(var n in new[]{"p","b","m","n","e","k","s","t","d"})c.Parameters.AddWithValue("$"+n,"");
                using var seen=db.CreateCommand();seen.CommandText="INSERT INTO seen VALUES($p)";seen.Parameters.Add("$p",SqliteType.Text);
                foreach(var f in folders.Where(f=>f.Model.Length>0)){
                    ct.ThrowIfCancellationRequested();
                    foreach(var info in new DirectoryInfo(f.Path).EnumerateFiles("*",Options)){
                        if(!LibraryPaths.Media(info.Name))continue;
                        var p=Path.GetRelativePath(root,info.FullName);var ext=info.Extension.ToLowerInvariant();
                        object[] vals=[p,f.Brand,f.Model,info.Name,ext,LibraryPaths.Videos.Contains(ext)?"video":"photo",info.Length,info.LastWriteTimeUtc.Ticks,info.LastWriteTime.ToString("yyyy-MM-dd")];
                        for(int i=0;i<vals.Length;i++)c.Parameters[i].Value=vals[i];c.ExecuteNonQuery();seen.Parameters[0].Value=p;seen.ExecuteNonQuery();
                    }
                }
                Exec(db,"DELETE FROM media WHERE path NOT IN(SELECT path FROM seen)");tx.Commit();
            }
            Interlocked.Increment(ref Revision);
            while(true){
                ct.ThrowIfCancellationRequested();var next=new List<(string Path,long Time)>();
                using(var c=db.CreateCommand()){c.CommandText="SELECT path,mtime FROM media WHERE ready=0 LIMIT 80";using var r=c.ExecuteReader();while(r.Read())next.Add((r.GetString(0),r.GetInt64(1)));}
                if(next.Count==0)break;
                Status="正在补充拍摄日期与地点";
                var rows=await Task.WhenAll(next.Chunk(10).Select(async chunk=>{
                    var result=new List<(string Path,long Time,string Date,string Place,long Captured)>();
                    foreach(var f in chunk){ct.ThrowIfCancellationRequested();var meta=await Metadata(Path.Combine(root,f.Path));result.Add((f.Path,f.Time,meta.Date,meta.Place,meta.Captured));}return result;
                }));
                using(var tx=db.BeginTransaction()){
                    using var c=db.CreateCommand();c.CommandText="UPDATE media SET ready=1,date=COALESCE(NULLIF($d,''),date),place=$l,capture_ticks=$c WHERE path=$p AND mtime=$t";
                    foreach(var n in new[]{"d","l","p","t","c"})c.Parameters.AddWithValue("$"+n,"");
                    foreach(var row in rows.SelectMany(x=>x)){c.Parameters[0].Value=row.Date;c.Parameters[1].Value=row.Place;c.Parameters[2].Value=row.Path;c.Parameters[3].Value=row.Time;c.Parameters[4].Value=row.Captured;c.ExecuteNonQuery();}tx.Commit();
                }
            }
            Status="索引已就绪";Interlocked.Increment(ref Revision);
        }catch(OperationCanceledException){}catch(Exception e){Status="索引中断 · "+e.Message;}
    }
    static async Task<(string Date,string Place,long Captured)> Metadata(string path)
    {
        try{
            var f=await StorageFile.GetFileFromPathAsync(path);var p=await f.Properties.RetrievePropertiesAsync(["System.Photo.DateTaken","System.Media.DateEncoded","System.GPS.LatitudeDecimal","System.GPS.LongitudeDecimal","System.GPS.Latitude","System.GPS.Longitude","System.GPS.LatitudeRef","System.GPS.LongitudeRef"]);
            string date="";long captured=0;foreach(var key in new[]{"System.Photo.DateTaken","System.Media.DateEncoded"})if(p.TryGetValue(key,out var val)&&val is DateTimeOffset d){date=d.ToString("yyyy-MM-dd");captured=d.UtcTicks;break;}
            double? Coordinate(string n,string neg){
                if(p.TryGetValue("System.GPS."+n+"Decimal",out var dec)&&dec is double number)return number;
                if(p.TryGetValue("System.GPS."+n,out var raw)&&raw is double[] a&&a.Length>=3&&p.TryGetValue("System.GPS."+n+"Ref",out var sign))
                    return (a[0]+a[1]/60+a[2]/3600)*(string.Equals(sign?.ToString(),neg,StringComparison.OrdinalIgnoreCase)?-1:1);
                return null;
            }
            var lat=Coordinate("Latitude","S");var lon=Coordinate("Longitude","W");return(date,lat.HasValue&&lon.HasValue?Geography.Find(lat.Value,lon.Value):"",captured);
        }catch{return("","",0); }
    }
    public object Query(JsonElement a)
    {
        using var db=Open();using var c=db.CreateCommand();var clauses=new List<string>();
        void Filter(string prop,string sql){
            if(!a.TryGetProperty(prop,out var v)||v.GetString() is not {Length:>0} value)return;
            clauses.Add(sql);c.Parameters.AddWithValue("$"+prop,value);
        }
        Filter("brand","brand=$brand");Filter("model","model=$model");
        Filter("brandText","instr(lower(brand),lower($brandText))>0");
        Filter("modelText","instr(lower(model),lower($modelText))>0");
        Filter("kind","(kind=$kind OR ext=$kind)");
        Filter("after","date >= $after");Filter("before","date <= $before");Filter("place","(($place='未知' AND manual='' AND place='') OR instr(lower(COALESCE(NULLIF(manual,''),place)),lower($place))>0)");
        Filter("search","instr(lower(brand||' '||model||' '||name),lower($search))>0");
        var where=clauses.Count==0?"":" WHERE "+string.Join(" AND ",clauses);
        c.CommandText="SELECT count(*),coalesce(sum(size),0),count(case when kind='video' then 1 end) FROM media"+where;
        long total,bytes,videos;using(var r=c.ExecuteReader()){r.Read();total=r.GetInt64(0);bytes=r.GetInt64(1);videos=r.GetInt64(2);}
        string order=a.TryGetProperty("sort",out var s)?s.GetString() switch{"name"=>"name COLLATE NOCASE,path","name_desc"=>"name COLLATE NOCASE DESC,path","old"=>"date,path","size"=>"size DESC,path",_=>"date DESC,path"}:"date DESC,path";
        c.CommandText="SELECT path,name,brand,model,kind,date,COALESCE(NULLIF(manual,''),place),size FROM media"+where+" ORDER BY "+order+" LIMIT 120 OFFSET $offset";
        c.Parameters.AddWithValue("$offset",a.TryGetProperty("offset",out var o)?Math.Max(0,o.GetInt32()):0);
        using var reader=c.ExecuteReader();var items=new List<object>();while(reader.Read())items.Add(new{path=reader.GetString(0),name=reader.GetString(1),brand=reader.GetString(2),model=reader.GetString(3),kind=reader.GetString(4),date=reader.GetString(5),place=reader.GetString(6),size=reader.GetInt64(7)});
        return new{items,total,bytes,videos};
    }
    public void Label(IEnumerable<string> paths,string label)
    {
        using var db=Open();using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.CommandText="UPDATE media SET manual=$l WHERE path=$p";c.Parameters.AddWithValue("$l",label.Trim());var p=c.Parameters.Add("$p",SqliteType.Text);
        foreach(var path in paths){p.Value=Path.GetRelativePath(root,LibraryPaths.Resolve(root,path,3,3));c.ExecuteNonQuery();}tx.Commit();
    }
    public void Relocate(string source,string dest,bool copy){
        using var db=Open();using var c=db.CreateCommand();c.CommandText="INSERT OR REPLACE INTO media SELECT $new,$b,$m,$n,ext,kind,size,mtime,date,place,manual,ready,capture_ticks FROM media WHERE path=$old";
        var parts=Path.GetRelativePath(root,dest).Split(Path.DirectorySeparatorChar);
        if(parts.Length!=3)return;
        c.Parameters.AddWithValue("$new",Path.GetRelativePath(root,dest));c.Parameters.AddWithValue("$b",parts[0]);c.Parameters.AddWithValue("$m",parts[1]);c.Parameters.AddWithValue("$n",parts[2]);c.Parameters.AddWithValue("$old",Path.GetRelativePath(root,source));c.ExecuteNonQuery();
    }
}