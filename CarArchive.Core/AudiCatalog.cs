using System.Text.RegularExpressions;

namespace CarArchive.Core;

internal static class AudiCatalog
{
    private const RegexOptions IgnoreCase=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    private static readonly Regex SeriesPrefix=new(
        @"^(100|RS\s*Q\d+|SQ\d+|RS\s*\d+|[ASQ]\d+|R8|TT(?:\s*RS|S)?|E5|e[- ]tron)(?=$|[\s-]|L\b)",IgnoreCase);
    private static readonly Regex ChassisCode=new(@"^[BCD]\d+$",IgnoreCase);

    public static BrandModelRow Format(BrandModelRow row,CarIdentity? identity=null)
    {
        var model=Regex.Replace(row.Folder,@"\s*\([^()]+\)\s*$","").Trim();
        model=Regex.Replace(model,@"^Audi\s+","",IgnoreCase);
        var electric=Regex.IsMatch(model,@"\be[- ]tron\b",IgnoreCase);
        var prefix=SeriesPrefix.Match(model).Value;
        var series=prefix.ToUpperInvariant().Replace(" ","");
        if (Regex.IsMatch(model,@"\bConcept\b",IgnoreCase)) series="Concept";
        else if (series.StartsWith("TT",StringComparison.Ordinal)) series="TT";
        else if (series is "A6" or "S6" && electric) series+=" e-tron";
        else if (series=="S6") series="A6";
        else if (series.StartsWith("RSQ",StringComparison.Ordinal)) series="RS "+series[2..];
        else if (series is "E-TRON" or "ETRON") series="e-tron";
        else if (series.Length==0) series=row.Series;

        var designation=BrandWorkbook.Designation(row.Folder);
        if (designation.Length==0 && series!="Concept")
        {
            var code=identity?.Code??row.Code;
            designation=ChassisCode.IsMatch(code)?code:NamingText.Generation(identity?.Generation??row.Code);
        }
        if (ChassisCode.IsMatch(designation)) designation=designation.ToUpperInvariant();
        else if (NamingText.Generation(designation) is {Length:>0} ordinal) designation=ordinal;
        var phase=BrandWorkbook.FolderPhase(row.Folder,sourcePhase:row.Phase);
        var years=NamingText.Years(row.Years);
        if (years.Length==0 && Regex.IsMatch(row.Years.Trim(),@"^(?:18|19|20)\d{2}(?:\s*[-–—])?$")) years=row.Years.Trim();
        return row with { Series=series,Code=designation,Phase=phase,Years=years };
    }

    public static BrandModelRow CompleteYears(BrandModelRow row,IEnumerable<BrandModelRow> existing)
    {
        // A dated model only contributes to its own subseries and exact facelift stage.
        // Require two sources agreeing on one range before inferring it for another trim.
        if (row.Years.Length>0 || row.Series.Length==0 || row.Code.Length==0) return row;
        var target=YearScope(row);
        var matches=existing.Where(other=>other.Years.Length>0 && YearScope(other)==target)
            .Select(other=>(other.Folder,Years:NamingText.Years(other.Years))).Where(other=>other.Years.Length>0)
            .DistinctBy(other=>other.Folder,StringComparer.OrdinalIgnoreCase).ToArray();
        var years=matches.Select(other=>other.Years).Distinct().Take(2).ToArray();
        return matches.Length>=2 && years.Length==1 ? row with {Years=years[0]} : row;
    }

    private static (string Series,string Code,string Phase,string Body) YearScope(BrandModelRow row)
    {
        var body=Regex.Match(row.Folder,@"^TT\s*RS\b|^TTS\b|\b(?:Sportback|Avant|Cabriolet|Roadster|Coupe|Spyder|allroad|Sedan|e[- ]tron)\b",IgnoreCase).Value;
        return (NamingText.Key(row.Series),NamingText.Key(row.Code),NamingText.Phase(row.Phase),NamingText.Key(body));
    }
}
