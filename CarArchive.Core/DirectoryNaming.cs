using System.Text.RegularExpressions;

namespace CarArchive.Core;

internal static class DirectoryNaming
{
    private const RegexOptions IgnoreCase=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;

    public static string AudiPlatform(string family,string model)
    {
        if (Regex.IsMatch(model,@"\be[- ]tron\b",IgnoreCase) || Regex.IsMatch(family,@"\be[- ]tron\b",IgnoreCase)) return "";
        var badge=Regex.Match(model,@"^(?:RS|A|S)\s*([4-8])(?=\b|L\b)",IgnoreCase);
        if (!badge.Success) badge=Regex.Match(family,@"^[AS]([4-8])$",IgnoreCase);
        return badge.Groups[1].Value switch {"4" or "5"=>"B","6" or "7"=>"C","8"=>"D",_=>""};
    }

    public static string AudiLine(string model)
    {
        var seen=false;
        return NamingText.Clean(Regex.Replace(model,
            @"\bS[ _-]?line\b(?:[ -]+(?:(?:sports?|exterior|interior)[ -]+)*(?:package|paket|pack)\b)?",
            m => { if(seen) return ""; seen=true; return "S-line"; }, IgnoreCase));
    }

    public static string AudiModel(string model)
    {
        model=Regex.Replace(model,@"^RS\s*Q\s*(\d)","RS Q$1",IgnoreCase);
        model=Regex.Replace(model,@"^SQ\s+(\d)","SQ$1",IgnoreCase);
        model=Regex.Replace(model,@"\bRS\s+(\d)","RS$1",IgnoreCase);
        model=Regex.Replace(model,@"\b([AS]\d)\s+L\b","$1L",IgnoreCase);
        if (Regex.IsMatch(model,@"^(?:A|S|RS)[46]L?(?:\s|$)",IgnoreCase))
            model=Regex.Replace(model,@"\bSedan\b"," ",IgnoreCase);
        return AudiLine(model);
    }

    public static CarIdentity NamingIdentity(CarIdentity identity,string brand)
    {
        var package=identity.Package;
        if(NamingText.PolicyBrand(brand)=="bmw")
        {
            // An abbreviated variant may omit a drive badge present on the same official designation.
            var official=NamingText.StripBrand(identity.OfficialName,identity.Brand);
            var variant=NamingText.StripBrand(identity.Variant,identity.Brand);
            var bare=Regex.Replace(official,@"\b(?:M\s+)?x[ -]?Drive(?=\d|\b)","",IgnoreCase);
            if(variant.Length>0 && bare!=official && ModelKey(brand,bare)==ModelKey(brand,variant))
            {
                identity=identity.Clone();
                identity.Variant=official;
            }
        }
        if (NamingText.PolicyBrand(brand)=="bmw")
            package=Regex.Replace(package,@"\bM[ -]Sport Package\b","M Sport",IgnoreCase);
        else if (NamingPolicies.CanonicalBrand(brand)=="mercedes amg")
            package=Regex.Replace(package,@"\bAMG\s+(?=(?:(?:Exterior|Interior)\s+)?Night Package|Aerodynamics Package)","",IgnoreCase);
        if (package==identity.Package) return identity;
        var copy=identity.Clone();
        copy.Package=package;
        return copy;
    }

    public static string ApplyModel(string model,string brand,string family)
    {
        if (NamingText.PolicyBrand(brand)=="bmw")
        {
            var badge=Regex.Match(model,@"^M?([1-8])\d{2}(?=[a-z]|\b)",IgnoreCase);
            if (badge.Success && (family.Length==0 || family.Equals(badge.Groups[1].Value+" Series",StringComparison.OrdinalIgnoreCase)))
                model=badge.Groups[1].Value+" Series "+model;
            return Regex.Replace(model,@"\bM[ -]Sport(?: Package)?\b","M Sport",IgnoreCase);
        }
        if (NamingText.PolicyBrand(brand)=="audi") return AudiModel(model);
        if (NamingText.PolicyBrand(brand)!="mercedes") return model;
        if (NamingPolicies.CanonicalBrand(brand)=="mercedes amg")
            model=Regex.Replace(model,@"^([A-Z]{1,3})-Class\s+(?=\1\s*\d)","",IgnoreCase);
        return Regex.Replace(model,@"^(?<family>[A-Z]+-Class\s+)?(?<badge>[A-Z]{1,3})[ -]*(?<number>\d{2,3})(?=\b)",match=>
        {
            var badge=match.Groups["badge"].Value;
            return BadgeSeries.Contains(badge)?match.Groups["family"].Value+badge.ToUpperInvariant()+" "+match.Groups["number"].Value:match.Value;
        },IgnoreCase);
    }

    private static readonly HashSet<string> BadgeSeries=new(StringComparer.OrdinalIgnoreCase)
    {
        "A","B","C","E","S","G","CL","CLA","CLE","CLK","CLS","GL","GLA","GLB","GLC","GLE","GLK","GLS","ML","R","SL","SLC","SLK",
        "V","EQE","EQS","GT","X"
    };

    public static string ModelKey(string brand,string model)
    {
        model=NamingText.WithoutDrivetrain(NamingText.StripBrand(model,brand),brand);
        if (NamingText.PolicyBrand(brand)=="bmw")
        {
            model=Regex.Replace(model,@"^([1-8]) Series\s+(?=M?\1\d{2})","",IgnoreCase);
            model=Regex.Replace(model,@"\bM[ -]Sport(?: Package)?\b","M Sport",IgnoreCase);
        }
        else if (NamingText.PolicyBrand(brand)=="audi") model=AudiModel(model);
        else if (NamingText.PolicyBrand(brand)=="mercedes")
        {
            var amg=NamingPolicies.CanonicalBrand(brand)=="mercedes amg";
            if (amg) model=NamingPolicies.Model(model,"",new() {ModelConvention="AMG"});
            model=Regex.Replace(model,@"^([A-Z]{1,3})-Class\s+(?=\1\s*\d)","",IgnoreCase);
        }
        return LocalModelSpelling.Key(model);
    }

    public static bool CompatibleAlias(string brand,string model,string alias)
    {
        static IEnumerable<string> Numbers(string key)=>Regex.Matches(key,@"\d+").Select(match=>match.Value);
        return Numbers(ModelKey(brand,model)).SequenceEqual(Numbers(ModelKey(brand,alias)));
    }

    public static NamingGuideEntry? Match(NamingGuide guide,string brand,string model,string family,
        CarIdentity identity,string generation,string code,string phase,string years,IReadOnlySet<string>? existing=null)
    {
        var original=NamingText.FullModel(identity,false);
        var variant=NamingText.StripBrand(identity.Variant,brand);
        var official=NamingText.StripBrand(identity.OfficialName,brand);
        var raw=identity.Package.Length==0?new[]{variant,official}.Where(value=>value.Length>0).ToArray():[];
        var rawKeys=raw.Select(NamingText.Key).ToHashSet();
        var keys=new[]{model,NamingText.FullModel(identity),original}.Concat(raw)
            .Select(value=>ModelKey(brand,value)).Where(value=>value.Length>0).Distinct();
        // A shorter officialName or a historical alias must not override a more specific variant.
        var fullKeys=new[]{model,NamingText.FullModel(identity)}.Select(value=>ModelKey(brand,value))
            .Where(value=>value.Length>0).ToHashSet();
        var originalKey=ModelKey(brand,original);
        var candidates=keys.SelectMany(key=>guide.Index.Endpoints(brand,key))
            .Where(entry=>{
                var key=ModelKey(brand,entry.Model);
                return fullKeys.Contains(key) || (originalKey==key && NamingText.Key(entry.Family)==NamingText.Key(family));
            }).Distinct();
        var requestedCodes=new[]{code,identity.Code}.Select(NamingText.Key).Where(value=>value.Length>0).ToHashSet();
        var explicitCode=NamingText.Key(code).Replace(" ","");
        var codePattern=NamingText.PolicyBrand(brand) switch
        {
            "audi"=>@"^[bcd]\d+$",
            "bmw"=>@"^[a-z]{1,2}\d{1,2}[a-z]?$",
            "mercedes"=>@"^[a-z]{1,2}\d{3}[a-z]?$",
            _=>""
        };
        var explicitPlatform=codePattern.Length>0 && Regex.IsMatch(explicitCode,codePattern);
        var requestedPhase=NamingText.Phase(phase);
        var matches=new List<(NamingGuideEntry Entry,int Score)>();
        foreach (var entry in candidates)
        {
            if (existing is not null && !existing.Contains(entry.Folder)) continue;
            if (NamingText.WithoutDrivetrain(entry.Model,brand)!=entry.Model && NamingText.PolicyBrand(brand)!="bmw") continue;
            if (NamingText.Phase(entry.Phase)!=requestedPhase) continue;
            var physicalCode=NamingText.Key(entry.Code).Replace(" ","");
            // Previously recognized aliases can disagree with a chassis printed in the folder name.
            if (explicitPlatform && explicitCode!=physicalCode && Regex.IsMatch(physicalCode,codePattern)) continue;
            var knownCodes=new[]{entry.Code,entry.RawCode}.Select(NamingText.Key).Where(value=>value.Length>0).ToArray();
            var codeMatches=knownCodes.Any(requestedCodes.Contains);
            if (requestedCodes.Count>0 && knownCodes.Length>0 && !codeMatches) continue;
            var generationMatches=generation.Length>0 && entry.Generation==generation;
            if (generation.Length>0 && entry.Generation.Length>0 && !generationMatches && (!codeMatches || entry.Code.Length==0))
                continue;
            var yearSuffix=Regex.IsMatch(entry.Suffix,@"\b(?:18|19|20)\d{2}\s*[-–]\s*(?:18|19|20)\d{2}\b");
            var yearMatches=yearSuffix && years.Length>0 && years==entry.ProductionYears;
            if (yearSuffix && years.Length>0 && !yearMatches) continue;
            if (entry.Suffix.Length>0 && !codeMatches && !generationMatches && !yearMatches && (knownCodes.Length>0 || entry.Generation.Length>0 || yearSuffix))
                continue;
            var entryKey=NamingText.Key(entry.Model);
            var exactWords=entryKey==NamingText.Key(model);
            var exactRaw=rawKeys.Contains(entryKey) || entryKey==NamingText.Key(original);
            var literal=entry.Suffix.Length>0 ? entry.Folder.Split(" (")[0] : entry.Folder;
            var explicitSpelling=rawKeys.Contains(NamingText.Key(literal)) && NamingText.Key(literal)!=entryKey;
            var score=(explicitSpelling?8:0)+(codeMatches?64:0)+(generationMatches?16:0)+(yearMatches?8:0)+(exactRaw?32:0)+(exactWords?4:0)+
                (generationMatches && entry.Code.Length==0?2:0)+(NamingText.Key(entry.Family)==NamingText.Key(family)?1:0)-
                (entry.Warning.Contains("重复",StringComparison.Ordinal)?1:0);
            matches.Add((entry,score));
        }
        var ranked=matches.OrderByDescending(item=>item.Score).Take(2).ToArray();
        return ranked.Length>0 && (ranked.Length==1 || ranked[0].Score>ranked[1].Score)?ranked[0].Entry:null;
    }
}
