using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace CarArchive.Core;

public sealed record BrandDirectorySync(BrandCatalogSnapshot Snapshot,string[] Folders,bool FoldersChanged);

public static partial class BrandWorkbook
{
    private const string DirectoryIndexSheet="_CarArchive目录索引";
    private const string RetiredFoldersSheet="已移除目录";

    public static BrandDirectorySync Synchronize(string brandDirectory,
        Func<IEnumerable<BrandModelRow>> candidates,BrandCatalogCache? cache=null,CancellationToken ct=default)
    {
        var active=new Dictionary<string,string>(Names);
        var options=new EnumerationOptions {IgnoreInaccessible=false,
            AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System};
        foreach (var folder in Directory.EnumerateDirectories(brandDirectory,"*",options))
        {
            ct.ThrowIfCancellationRequested();
            active.Add(Path.GetFileName(folder),DirectoryId.Read(folder));
        }

        var path=SourcePath(brandDirectory);
        var source=Read(path,cache);
        if (source.Revision.Length==0 && active.Count==0) return new(source,[],false);

        var before=ReadDirectoryIndex(path);
        var expected=source.Rows.ToDictionary(row=>row.Folder,Names);
        var activeNames=active.Keys.ToDictionary(name=>name,Names);
        var missing=active.Keys.Where(folder=>!expected.ContainsKey(folder)).ToHashSet(Names);
        var retired=expected.Keys.Where(folder=>!active.ContainsKey(folder)).ToHashSet(Names);
        var caseEdits=source.Rows.Where(row=>activeNames.TryGetValue(row.Folder,out var name) && name!=row.Folder)
            .Select(row=>(From:row.Folder,To:activeNames[row.Folder]));
        var renamed=caseEdits.ToList();
        var addedIds=UniqueIds(active,missing);
        foreach (var pair in UniqueIds(before,retired))
        {
            if (!addedIds.TryGetValue(pair.Key,out var replacement)) continue;
            renamed.Add((pair.Value,replacement));
            missing.Remove(replacement);
            retired.Remove(pair.Value);
        }
        var foldersChanged=before.Count!=active.Count || !before.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(active.Keys);
        var indexChanged=foldersChanged || before.Any(pair=>active[pair.Key]!=pair.Value);
        if (renamed.Count==0 && missing.Count==0 && retired.Count==0 && !indexChanged)
            return new(source,active.Keys.ToArray(),false);

        ct.ThrowIfCancellationRequested();
        var brand=Path.GetFileName(brandDirectory);
        var known=missing.Count==0?new Dictionary<string,BrandModelRow>(Names):
            candidates().ToDictionary(row=>row.Folder,Names);
        Mutate(path,source.Revision,sheet=>
        {
            foreach (var (from,to) in renamed) sheet.RenameFolder(brand,from,to);
            foreach (var folder in retired) sheet.Retire(folder);
            foreach (var folder in missing)
            {
                var row=known.TryGetValue(folder,out var candidate)?ForBrand(brand,candidate):FromFolder(brand,folder);
                if (IsAudi(brand)) row=AudiCatalog.CompleteYears(row,source.Rows);
                sheet.Append(row);
            }
            if (indexChanged) sheet.WriteDirectoryIndex(active);
        });
        return new(Read(path,cache),active.Keys.ToArray(),foldersChanged);
    }

    private static Dictionary<string,string> UniqueIds(Dictionary<string,string> index,HashSet<string> eligible) =>
        index.Where(entry=>entry.Value.Length>0 && eligible.Contains(entry.Key))
            .GroupBy(entry=>entry.Value,StringComparer.Ordinal).Where(group=>group.Count()==1)
            .ToDictionary(group=>group.Key,group=>group.Single().Key,StringComparer.Ordinal);

    private static Dictionary<string,string> ReadDirectoryIndex(string path)
    {
        if (!File.Exists(path)) return new(Names);
        RejectLink(path);
        using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var doc=SpreadsheetDocument.Open(stream,false);
        return ReadDirectoryIndex(doc);
    }

    private static Dictionary<string,string> ReadDirectoryIndex(SpreadsheetDocument doc)
    {
        var result=new Dictionary<string,string>(Names);
        var part=AuxiliaryPart(doc,DirectoryIndexSheet,create:false);
        if (part is null) return result;
        var shared=SharedText(doc.WorkbookPart!);
        var data=part.Worksheet?.GetFirstChild<SheetData>()??throw new InvalidDataException("车型目录索引无法读取。");
        foreach (var row in data.Elements<Row>().Skip(1))
        {
            var cells=row.Elements<Cell>().ToDictionary(ColumnNumber);
            var folder=CellText(cells.GetValueOrDefault(1),shared);
            if (folder.Length>0) result[folder]=CellText(cells.GetValueOrDefault(2),shared);
        }
        return result;
    }

    private static WorksheetPart? AuxiliaryPart(SpreadsheetDocument doc,string name,bool create)
    {
        var book=doc.WorkbookPart!;
        var sheets=book.Workbook?.Sheets??throw new InvalidDataException("车型资料工作簿缺少工作表目录。");
        var sheet=sheets.Elements<Sheet>().FirstOrDefault(item=>item.Name?.Value==name);
        if (sheet?.Id?.Value is string id) return (WorksheetPart)book.GetPartById(id);
        if (!create) return null;
        var part=book.AddNewPart<WorksheetPart>();
        part.Worksheet=new Worksheet(new SheetData());
        sheets.Append(new Sheet {Name=name,Id=book.GetIdOfPart(part),State=SheetStateValues.Hidden,
            SheetId=sheets.Elements<Sheet>().Select(item=>item.SheetId?.Value??0).DefaultIfEmpty(0u).Max()+1});
        book.Workbook.Save();
        return part;
    }

    private static void AddAuxiliaryRow(SheetData data,uint index,IReadOnlyList<string> values)
    {
        var row=new Row {RowIndex=index};
        for (var i=0;i<values.Count;i++) SetCell(row,i+1,values[i]);
        data.Append(row);
    }

    private sealed partial class SheetRows
    {
        public void RenameFolder(string brand,string from,string to)
        {
            var entry=Rows[from];
            var old=FromFolder(brand,from);
            var suggested=FromFolder(brand,to);
            var current=entry.Value;
            SetFolder(entry.Row,to);
            foreach (var field in new[]{"series","code","phase"})
            {
                var currentValue=current.Get(field);
                var value=suggested.Get(field);
                if (Names.Equals(currentValue,old.Get(field)) || currentValue.Length==0)
                {
                    Set(entry.Row,field,value);
                    current=current.With(field,value);
                }
            }
            Rows.Remove(from);
            Rows.Add(to,(entry.Row,current with {Folder=to}));
        }

        public void Retire(string folder)
        {
            var entry=Rows[folder];
            var previous=AuxiliaryPart(document,RetiredFoldersSheet,create:true)!;
            var worksheet=previous.Worksheet??throw new InvalidDataException("已移除目录工作表无法读取。");
            var data=worksheet.GetFirstChild<SheetData>()!;
            if (!data.HasChildren) AddAuxiliaryRow(data,1,Headers);
            var id=(data.Elements<Row>().Last().RowIndex?.Value??1)+1;
            AddAuxiliaryRow(data,id,[entry.Value.Folder,..Fields.Select(entry.Value.Get)]);
            worksheet.Save();
            entry.Row.Remove();
            Rows.Remove(folder);
        }

        public void WriteDirectoryIndex(Dictionary<string,string> directories)
        {
            var index=AuxiliaryPart(document,DirectoryIndexSheet,create:true)!;
            var worksheet=index.Worksheet??throw new InvalidDataException("车型目录索引无法读取。");
            var data=worksheet.GetFirstChild<SheetData>()!;
            data.RemoveAllChildren();
            AddAuxiliaryRow(data,1,["车型目录","文件系统标识"]);
            uint row=2;
            foreach (var (folder,id) in directories)
                AddAuxiliaryRow(data,row++,[folder,id]);
            worksheet.Save();
        }

        public void RememberAddedDirectories(string directory,IEnumerable<BrandModelRow> rows)
        {
            var identities=ReadDirectoryIndex(document);
            var changed=false;
            foreach (var row in rows)
            {
                if (Path.GetFileName(row.Folder)!=row.Folder) continue;
                var path=Path.Combine(directory,row.Folder);
                if (!Directory.Exists(path)) continue;
                identities[row.Folder]=DirectoryId.Read(path);
                changed=true;
            }
            if (changed) WriteDirectoryIndex(identities);
        }
    }

    private static class DirectoryId
    {
        public static string Read(string path)
        {
            if (!OperatingSystem.IsWindows()) return "";
            const uint directoryFlags=0x02000000|0x00200000; // Open a directory without following links.
            using var handle=CreateFile(path,0,FileShare.ReadWrite|FileShare.Delete,IntPtr.Zero,FileMode.Open,directoryFlags,IntPtr.Zero);
            if (handle.IsInvalid || !GetFileInformationByHandle(handle,out var info) ||
                ((FileAttributes)info.Attributes).HasFlag(FileAttributes.ReparsePoint) ||
                (info.IndexHigh==0 && info.IndexLow==0)) return "";
            return $"{info.Volume:x8}{info.IndexHigh:x8}{info.IndexLow:x8}{info.CreationHigh:x8}{info.CreationLow:x8}";
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInfo
        {
            public uint Attributes,CreationLow,CreationHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,
                Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        }

        [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern SafeFileHandle CreateFile(string path,uint access,FileShare share,IntPtr security,
            FileMode mode,uint flags,IntPtr template);

        [DllImport("kernel32.dll",SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfo info);
    }
}
