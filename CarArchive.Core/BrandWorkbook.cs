using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace CarArchive.Core;

public sealed record BrandModelRow(string Folder, string Series="", string Code="", string Phase="", string Years="", string WorldwideLimit="")
{
    public static BrandModelRow FromIdentity(string folder,CarIdentity identity,string? brand=null)
    {
        var row=new BrandModelRow(folder,identity.Series,BrandWorkbook.Designation(folder,identity.Code,identity.Generation),identity.Phase,identity.ProductionYears,identity.WorldwideLimit);
        return BrandWorkbook.ForBrand(brand??identity.Brand,row,identity);
    }

    public string Get(string column) => column switch
    {
        "series"=>Series,"code"=>Code,"phase"=>Phase,"years"=>Years,"worldwideLimit"=>WorldwideLimit,
        _=>throw new ArgumentException("此列不可编辑。")
    };

    public BrandModelRow With(string column,string value) => column switch
    {
        "series"=>this with { Series=value },"code"=>this with { Code=value },
        "phase"=>this with { Phase=value },"years"=>this with { Years=value },"worldwideLimit"=>this with { WorldwideLimit=value },
        _=>throw new ArgumentException("此列不可编辑。")
    };
}

public sealed record BrandCatalogSnapshot(string Revision,IReadOnlyList<BrandModelRow> Rows);
public sealed record BrandCatalogWrite(string JobId,string Root,string Brand,BrandModelRow Row);

/// <summary>The brand workbook owns catalog data. Callers serialize mutations with the library writer.</summary>
public static partial class BrandWorkbook
{
    public const string FileName="车型资料.xlsx";
    private const string SheetName="车型资料";
    private static readonly string[] Headers=["目录名称","车系","代号","中改","年份","全球限量"];
    private static readonly string[] Fields=["series","code","phase","years","worldwideLimit"];
    private static readonly StringComparer Names=StringComparer.OrdinalIgnoreCase;

    public static string SourcePath(string brandDirectory)=>Path.Combine(brandDirectory,FileName);

    public static IReadOnlyList<BrandModelRow> GuideRows(string brand)
        => BuiltInNamingGuide.Load().Inventory.Where(row=>Names.Equals(row.Brand,brand))
            .Select(row=>ForBrand(brand,new BrandModelRow(row.Folder,row.Family,
                Designation(row.Folder,row.RawCode.Length>0?row.RawCode:row.Code,row.Generation),row.Phase,row.ProductionYears))).ToArray();

    internal static bool IsAudi(string brand)=>NamingText.PolicyBrand(brand)=="audi";

    internal static BrandModelRow ForBrand(string brand,BrandModelRow row,CarIdentity? identity=null)
        => IsAudi(brand)?AudiCatalog.Format(row,identity):row;

    public static BrandModelRow FromFolder(string brand,string folder)
    {
        var title=Regex.Replace(folder,@"\s*\([^()]+\)\s*$","").Trim();
        var series=NamingText.Family(brand,"",title);
        return ForBrand(brand,new(folder,series,Designation(folder),FolderPhase(folder)));
    }

    internal static string FolderPhase(string folder,string sourcePhase="")
    {
        var suffix=Regex.Match(folder,@"\(([^()]+)\)\s*$").Groups[1].Value;
        if (suffix.Length==0) return NamingText.Phase(sourcePhase);
        var designation=Designation(folder);
        if (designation.Length>0 && suffix.TrimStart().StartsWith(designation,StringComparison.OrdinalIgnoreCase))
            suffix=suffix.TrimStart()[designation.Length..].TrimStart();
        var phase=Regex.Match(suffix,@"(?:(?:\d{1,2}(?:st|nd|rd|th))[ _]+)?(?:Pre[- ]?Facelift|Facec?lift|LCI)(?=\W|$)",RegexOptions.IgnoreCase).Value;
        if (phase.Length==0) return "";
        var normalized=NamingText.Phase(phase.Replace("Faceclift","Facelift",StringComparison.OrdinalIgnoreCase));
        return phase.EndsWith("LCI",StringComparison.OrdinalIgnoreCase)?normalized.Replace("Facelift","LCI",StringComparison.Ordinal):normalized;
    }

    public static string Designation(string folder,string code="",string generation="")
    {
        var suffix=Regex.Match(folder,@"\(([^()]+)\)\s*$").Groups[1].Value.Trim();
        if (suffix.Length==0)
        {
            var roman=Regex.Match(folder,@"^Phantom\s+([IVXL]+)$",RegexOptions.IgnoreCase);
            if (roman.Success && NamingText.RomanNumber(roman.Groups[1].Value)>0) return roman.Groups[1].Value.ToUpperInvariant();
        }
        else
        {
            suffix=Regex.Replace(suffix,@"(?<!\w)\d{1,2}(?:st|nd|rd|th)_(?:Facelift|LCI)\b"," ",RegexOptions.IgnoreCase);
            var beforePhase=Regex.Replace(suffix,@"\s+(?:(?:\d{1,2}(?:st|nd|rd|th))[ _]+)?(?:Pre[- ]?Facelift|Facelift|Faceclift|LCI|Late|Later)\b.*$","",RegexOptions.IgnoreCase).Trim();
            var number=Regex.Match(beforePhase,@"^(?:\d{1,2}(?:st|nd|rd|th)|(?:Mk|Mark|Series)\s*(?:[IVXL]+|\d{1,2})|[IVXL]{1,5})(?=$|[ ,])",RegexOptions.IgnoreCase);
            if (number.Success && (!Regex.IsMatch(number.Value,@"^[IVXL]+$",RegexOptions.IgnoreCase) ||
                NamingText.RomanNumber(number.Value)>0)) return number.Value;
            var candidate=beforePhase.Split(',')[0].Trim();
            if (Regex.IsMatch(candidate,@"^(?:Type\s+[A-Z0-9][A-Z0-9-]*|[A-Z]{1,7}[- ]?\d+[A-Z0-9]*(?:\.\d+)?|\d{1,3}(?:\.\d+)?|\d[A-Z]\d?|[A-Z]\d?[A-Z]{1,3}|G-(?:Series|Model))$",RegexOptions.IgnoreCase)
                && !candidate.Equals("LCI",StringComparison.OrdinalIgnoreCase)) return candidate;
        }
        return string.IsNullOrWhiteSpace(code)?NamingText.Generation(generation):code;
    }

    public static void CheckRename(string brandDirectory,string from,string to)
    {
        var path=SourcePath(brandDirectory);
        if (!File.Exists(path)) return;
        var rows=Read(path).Rows;
        if (!Names.Equals(from,to) && rows.Any(row=>Names.Equals(row.Folder,from)) && rows.Any(row=>Names.Equals(row.Folder,to)))
            throw new IOException("新目录名称已有车型资料记录，请先在 Excel 中处理冲突。");
    }

    public static string Revision(string path)
    {
        RejectLink(path);
        try
        {
            using var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            return Convert.ToHexString(SHA256.HashData(source));
        }
        catch (FileNotFoundException) {return "";}
        catch (DirectoryNotFoundException) {return "";}
    }

    public static BrandCatalogSnapshot Read(string path,BrandCatalogCache? cache=null)
    {
        var revision=Revision(path);
        if (revision.Length==0) {cache?.Invalidate(path);return new("",[]);}
        if (cache?.Get(path,revision) is {} cached) return new(revision,cached);
        using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var doc=SpreadsheetDocument.Open(stream,false);
        var sheet=new SheetRows(doc);
        var rows=sheet.Rows.Values.Select(row=>row.Value).ToArray();
        if (Revision(path)!=revision) throw new IOException("车型资料正在更改，请稍后重试。");
        cache?.Put(path,revision,rows);
        return new(revision,rows);
    }

    public static void EnsureRows(string brandDirectory,IEnumerable<BrandModelRow> candidates)
    {
        var path=SourcePath(brandDirectory);
        var existing=Read(path);
        var found=existing.Rows.Select(row=>row.Folder).ToHashSet(Names);
        var brand=Path.GetFileName(brandDirectory);
        var missing=candidates.Where(row=>found.Add(row.Folder))
            .Select(row=>IsAudi(brand)?AudiCatalog.CompleteYears(ForBrand(brand,row),existing.Rows):row).ToArray();
        if (missing.Length==0) return;
        Mutate(path,existing.Revision,sheet=>
        {
            foreach (var row in missing) sheet.Append(row);
            sheet.RememberAddedDirectories(brandDirectory,missing);
        });
    }

    public static BrandCatalogSnapshot Edit(string brandDirectory,string folder,string column,string previous,string value)
    {
        var path=SourcePath(brandDirectory);
        var changed=false;
        for (var attempt=0;attempt<2;attempt++)
        {
            var snapshot=Read(path);
            var current=snapshot.Rows.FirstOrDefault(row=>Names.Equals(row.Folder,folder))??new BrandModelRow(folder);
            if (current.Get(column)!=previous && current.Get(column)!=value)
                throw new IOException("此单元格已在 Excel 或其他窗口更改。请重新载入后再编辑。");
            if (current.Get(column)==value) return snapshot;
            try
            {
                Mutate(path,snapshot.Revision,sheet=>
                {
                    if (sheet.Rows.TryGetValue(folder,out var entry)) sheet.Set(entry.Row,column,value);
                    else sheet.Append(current.With(column,value));
                });
                changed=true;
                break;
            }
            catch (WorkbookChangedException) when (attempt==0) { }
        }
        if (!changed) throw new IOException("车型资料正在更改，请稍后重试。");
        return Read(path);
    }

    public static void Rename(string brandDirectory,string from,string to)
    {
        var path=SourcePath(brandDirectory);
        var snapshot=Read(path);
        if (from==to || !snapshot.Rows.Any(row=>Names.Equals(row.Folder,from))) return;
        if (!Names.Equals(from,to) && snapshot.Rows.Any(row=>Names.Equals(row.Folder,to)))
            throw new IOException("新目录名称已有车型资料，原资料已保留。");
        Mutate(path,snapshot.Revision,sheet=>
        {
            sheet.RenameFolder(Path.GetFileName(brandDirectory),from,to);
        });
    }

    private static void RejectLink(string path)
    {
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("车型资料文件是链接，请使用品牌目录内的实际工作簿。");
    }

    private sealed class WorkbookChangedException() : IOException("车型资料已更改，请重新载入后再操作。");

    private static void Mutate(string path,string revision,Action<SheetRows> update)
    {
        RejectLink(path);
        var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            if (revision.Length==0) Create(temporary);
            else File.Copy(path,temporary,false);
            if (Revision(path)!=revision) throw new WorkbookChangedException();
            using (var doc=SpreadsheetDocument.Open(temporary,true))
            {
                var sheet=new SheetRows(doc);
                update(sheet);
                sheet.Save();
            }
            using (var output=new FileStream(temporary,FileMode.Open,FileAccess.Write,FileShare.None)) output.Flush(true);
            if (revision.Length==0)
            {
                File.Move(temporary,path);
                return;
            }
            using (var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None))
                if (Convert.ToHexString(SHA256.HashData(source))!=revision) throw new WorkbookChangedException();

            // Windows requires closing the validation handle before replacement. Keep the exact
            // displaced version long enough to detect an external save in that interval.
            var installed=Revision(temporary);
            var recovery=path+"."+Guid.NewGuid().ToString("N")+".recovery.xlsx";
            File.Replace(temporary,path,recovery);
            if (Revision(recovery)==revision) File.Delete(recovery);
            else
            {
                if (Revision(path)==installed)
                {
                    File.Replace(recovery,path,null);
                    throw new WorkbookChangedException();
                }
                throw new IOException("车型资料被同时更改，先前版本已保存在："+Path.GetFileName(recovery));
            }
        }
        finally {if (File.Exists(temporary)) File.Delete(temporary);}
    }

    private static void Create(string path)
    {
        using var doc=SpreadsheetDocument.Create(path,SpreadsheetDocumentType.Workbook);
        var workbook=doc.AddWorkbookPart();
        workbook.Workbook=new Workbook();
        var part=workbook.AddNewPart<WorksheetPart>();
        var header=new Row { RowIndex=1 };
        for (var i=0;i<Headers.Length;i++) SetCell(header,i+1,Headers[i]);
        var data=new SheetData(header);
        part.Worksheet=new Worksheet(
            new SheetViews(new SheetView(new Pane { VerticalSplit=1,TopLeftCell="A2",ActivePane=PaneValues.BottomLeft,State=PaneStateValues.Frozen }) {WorkbookViewId=0}),
            new Columns(new Column {Min=1,Max=1,Width=38,CustomWidth=true},new Column {Min=2,Max=6,Width=22,CustomWidth=true}),
            data);
        workbook.Workbook.Append(new Sheets(new Sheet {Id=workbook.GetIdOfPart(part),SheetId=1,Name=SheetName}));
        part.Worksheet.Save();
        workbook.Workbook.Save();
    }

    private sealed partial class SheetRows
    {
        private readonly Worksheet worksheet;
        private readonly SpreadsheetDocument document;
        private readonly SheetData data;
        private readonly int[] columns;
        private uint next;
        public Dictionary<string,(Row Row,BrandModelRow Value)> Rows {get;}=new(Names);

        public SheetRows(SpreadsheetDocument doc)
        {
            document=doc;
            var book=doc.WorkbookPart??throw new InvalidDataException("车型资料工作簿无法读取。");
            var tab=book.Workbook?.Sheets?.Elements<Sheet>().FirstOrDefault(sheet=>sheet.Name?.Value==SheetName);
            if (tab?.Id?.Value is not string id || book.GetPartById(id) is not WorksheetPart part)
                throw new InvalidDataException("车型资料工作簿缺少「车型资料」工作表。");
            worksheet=part.Worksheet??throw new InvalidDataException("车型资料工作表无法读取。");
            data=worksheet.GetFirstChild<SheetData>()??throw new InvalidDataException("车型资料工作表缺少表头。");
            var shared=SharedText(book);
            string Value(Cell? cell)=>CellText(cell,shared);
            var sourceRows=data.Elements<Row>().ToArray();
            if (sourceRows.Length==0) throw new InvalidDataException("车型资料工作表缺少表头。");
            var headings=sourceRows[0].Elements<Cell>().ToLookup(cell=>Value(cell).Trim(),Names);
            columns=Headers.Select(title=>headings[title].Count()==1?ColumnNumber(headings[title].Single()):0).ToArray();
            if (columns.Any(column=>column==0)) throw new InvalidDataException("车型资料表头有缺失或重名，请修正后重新打开。");
            foreach (var row in sourceRows.Skip(1))
            {
                var cells=row.Elements<Cell>().ToDictionary(ColumnNumber);
                string Read(int field)=>Value(cells.GetValueOrDefault(columns[field]));
                var folder=Read(0);
                if (string.IsNullOrWhiteSpace(folder)) continue;
                if (!Rows.TryAdd(folder,(row,new(folder,Read(1),Read(2),Read(3),Read(4),Read(5)))))
                    throw new InvalidDataException("车型资料含重名目录行："+folder);
            }
            next=sourceRows.Max(row=>row.RowIndex?.Value??0)+1;
        }

        public void Append(BrandModelRow value)
        {
            var row=new Row {RowIndex=next++};
            data.Append(row);
            SetFolder(row,value.Folder);
            foreach (var field in Fields) Set(row,field,value.Get(field));
            Rows.Add(value.Folder,(row,value));
        }

        public void SetFolder(Row row,string folder)=>SetCell(row,columns[0],folder);
        public void Set(Row row,string field,string value)
        {
            var index=Array.IndexOf(Fields,field);
            if (index<0) throw new ArgumentException("此列不可编辑。");
            SetCell(row,columns[index+1],value);
        }
        public void Save()=>worksheet.Save();
    }

    private static string[] SharedText(WorkbookPart book)
        => book.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>().Select(item=>item.InnerText).ToArray()??[];

    private static string CellText(Cell? cell,string[] shared)
    {
        if (cell is null) return "";
        if (cell.DataType?.Value==CellValues.InlineString) return cell.InlineString?.InnerText??"";
        var raw=cell.CellValue?.Text??"";
        return cell.DataType?.Value==CellValues.SharedString && int.TryParse(raw,out var index) && index>=0 && index<shared.Length
            ? shared[index] : raw;
    }

    private static int ColumnNumber(Cell cell)
    {
        var column=0;
        foreach (var ch in cell.CellReference?.Value??"")
        {
            if (ch is < 'A' or > 'Z') break;
            column=checked(column*26+ch-'A'+1);
        }
        return column;
    }

    private static void SetCell(Row row,int column,string value)
    {
        if (value.Length>32767) throw new ArgumentException("单元格内容超过 Excel 长度限制。");
        var cell=row.Elements<Cell>().FirstOrDefault(c=>ColumnNumber(c)==column);
        if (cell is null)
        {
            var letters="";
            for (var c=column;c>0;c=(c-1)/26) letters=(char)('A'+(c-1)%26)+letters;
            cell=new Cell {CellReference=letters+row.RowIndex!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)};
            var after=row.Elements<Cell>().FirstOrDefault(c=>ColumnNumber(c)>column);
            if (after is null) row.Append(cell);else row.InsertBefore(cell,after);
        }
        cell.CellFormula=null;
        cell.CellValue=null;
        cell.DataType=CellValues.InlineString;
        cell.InlineString=new InlineString(new Text(value) {Space=SpaceProcessingModeValues.Preserve});
    }
}
