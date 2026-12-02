using System.Text.Json;
namespace ArchiveBrowser;
static class Geography
{
    record Area(string code,string name,double[][][] rings);
    record City(string Name,double Lat,double Lon);
    static readonly Lazy<(Area[] Areas,Dictionary<string,List<City>> Cities)> Data=new(()=>{
        var dir=Path.Combine(GalleryView.Install,"Geo");
        var areas=JsonSerializer.Deserialize<Area[]>(File.ReadAllBytes(Path.Combine(dir,"countries.json")))!;
        var cities=new Dictionary<string,List<City>>();using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir,"cities.json")));
        foreach(var row in doc.RootElement.EnumerateArray()){var code=row[0].GetString()!;if(!cities.TryGetValue(code,out var list))cities[code]=list=[];list.Add(new(row[1].GetString()!,row[2].GetDouble(),row[3].GetDouble()));}
        return(areas,cities);
    });
    static bool Inside(double[][] ring,double lat,double lon){
        bool result=false;for(int i=0,j=ring.Length-1;i<ring.Length;j=i++){var a=ring[i];var b=ring[j];if((a[1]>lat)!=(b[1]>lat)&&lon<(b[0]-a[0])*(lat-a[1])/(b[1]-a[1])+a[0])result=!result;}return result;
    }
    public static string Find(double lat,double lon){
        var data=Data.Value;var area=data.Areas.FirstOrDefault(a=>Inside(a.rings[0],lat,lon)&&!a.rings.Skip(1).Any(r=>Inside(r,lat,lon)));
        if(area==null)return "";if(!data.Cities.TryGetValue(area.code,out var cities))return area.name;
        double cos=Math.Cos(lat*Math.PI/180);var nearest=cities.MinBy(c=>Math.Pow(c.Lat-lat,2)+Math.Pow((c.Lon-lon)*cos,2));
        return nearest==null?area.name:area.name+" · "+nearest.Name;
    }
}