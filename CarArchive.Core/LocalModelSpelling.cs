using System.Text.RegularExpressions;
namespace CarArchive.Core;
public static class LocalModelSpelling
{
    // Equivalent body terminology and spacing can follow an existing model. Every numeric/model token remains significant.
    public static string Key(string name)
    {
        name=LatinText.English(name);
        name=Regex.Replace(name,@"\b(?:Station Wagon|Estate|Touring|Wagon)\b","wagon",RegexOptions.IgnoreCase);
        name=Regex.Replace(name,@"\b(?:Convertible|Cabriolet)\b","convertible",RegexOptions.IgnoreCase);
        name=Regex.Replace(name,@"\b(?:Sedan|Saloon)\b","sedan",RegexOptions.IgnoreCase);
        return Regex.Replace(NamingText.Key(name),@"\s+","");
    }
    public static string? Resolve(string model,string brand,string family,string code,string generation,NamingGuide? guide)
    {
        if(guide is null)return null;
        var key=Key(model);
        var entries=guide.Index.Family(NamingText.Key(brand),family)
            .Where(entry=>generation.Length==0 || entry.Generation.Length==0 || entry.Generation==generation)
            .Where(entry=>code.Length==0 || entry.Code.Length==0 || NamingText.Key(entry.Code)==NamingText.Key(code) || NamingText.Key(entry.RawCode)==NamingText.Key(code))
            .ToArray();

        var matches=Matches(key);
        if(matches.Length==0 && NamingText.PolicyBrand(brand)=="bmw" &&
            Regex.IsMatch(family,@"^[1-8] Series$",RegexOptions.IgnoreCase) &&
            Regex.IsMatch(model,@"^[1-8]\d{2}[a-z]+\b",RegexOptions.IgnoreCase))
        {
            matches=Matches(Key(family+" "+model));
        }
        return matches.Length==1?matches[0]:null;

        string[] Matches(string alias)=>entries.Where(entry=>Key(entry.Model)==alias)
            .Select(entry=>entry.Model).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
    }
}
