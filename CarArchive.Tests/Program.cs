using System.Net;
using System.Text;
using System.Text.Json;
using CarArchive.Core;

var tests = new List<(string Name,Func<Task> Test)>();
void Test(string name,Func<Task> run) => tests.Add((name,run));
void Assert(bool condition,string message="Assertion failed") { if(!condition) throw new Exception(message); }
async Task Throws<T>(Func<Task> run) where T:Exception { try { await run(); } catch(T) { return; } throw new Exception("Expected "+typeof(T).Name); }
var temp=Path.Combine(Path.GetTempPath(),"CarArchive-tests-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
string Area() { var p=Path.Combine(temp,Guid.NewGuid().ToString("N")); Directory.CreateDirectory(p); return p; }
PhotoGroup Group(string path) => new() { Photos=[new() { Path=path,OriginalPath=path }],GroupConfirmed=true };
async Task<string> Source(string area,string name="photo.jpg",string content="original photo bytes") { var p=Path.Combine(area,name); await File.WriteAllTextAsync(p,content); return p; }

Test("Catalog designation follows the physical folder and falls back to confirmed fields",()=> {
    Assert(BrandWorkbook.Designation("Mustang GT (6th Facelift)","S550")=="6th");
    Assert(BrandWorkbook.Designation("1 Series (E87 LCI)")=="E87");
    Assert(BrandWorkbook.Designation("911 Carrera (991.2)")=="991.2");
    Assert(BrandWorkbook.Designation("Golf (Mk 7)")=="Mk 7");
    Assert(BrandWorkbook.Designation("Car (1970-1977)")=="");
    Assert(BrandWorkbook.Designation("Car (2nd_Facelift)")=="");
    Assert(BrandWorkbook.Designation("Car",generation:"1st Generation")=="1st");
    var owner=Area();
    BrandWorkbook.EnsureRows(owner,[new("Mustang GT (6th)","Mustang","6th")]);
    BrandWorkbook.Rename(owner,"Mustang GT (6th)","Mustang GT (7th)");
    Assert(BrandWorkbook.Read(BrandWorkbook.SourcePath(owner)).Rows.Single().Code=="7th");
    return Task.CompletedTask;
});

Test("Audi catalog follows workbook series, generation and phase conventions",()=> {
    var cases=new (string Folder,string Series,string Code,string Phase)[]
    {
        ("A4L 40 TFSI (B9 Facelift)","A4","B9","Facelift"),
        ("A8L 3.0 (D3 2nd_Facelift)","A8","D3","2nd Facelift"),
        ("A8 (D3 1st Facelift)","A8","D3","1st Facelift"),
        ("Q2L S-line (1st)","Q2","1st",""),
        ("SQ5 Sportback (2nd Facelift)","SQ5","2nd","Facelift"),
        ("RS3 Sedan (3th Facelift)","RS3","3rd","Facelift"),
        ("RS Q3 Sportback (2nd)","RS Q3","2nd",""),
        ("RS5 Sportback (B9)","RS5","B9",""),
        ("A6 Avant e-tron (1st)","A6 e-tron","1st",""),
        ("S6 Sportback e-tron (1st)","S6 e-tron","1st",""),
        ("S6 (C8)","A6","C8",""),
        ("S8 (D5)","S8","D5",""),
        ("TTS Roadster (2nd Facelift)","TT","2nd","Facelift"),
        ("TT RS Coupe (3rd)","TT","3rd",""),
        ("Sport Quattro Concept","Concept","","")
    };
    foreach (var (folder,series,code,phase) in cases)
    {
        var row=BrandWorkbook.FromFolder("Audi",folder);
        Assert(row.Series==series && row.Code==code && row.Phase==phase, $"{folder}: {row}");
    }

    var owner=Directory.CreateDirectory(Path.Combine(Area(),"Audi")).FullName;
    BrandWorkbook.EnsureRows(owner,[new("Q7 (1st Facelift)","Q7","1st","Facelift","2009-2015"),
        new("Q7 3.0T S-line (1st Facelift)","Q7","1st","Facelift","2009-2015")]);
    var dated=BrandModelRow.FromIdentity("Q7 35 TFSI (1st Facelift)",new() {Brand="Audi",Series="Q7",Code="4L"});
    var undated=BrandModelRow.FromIdentity("Q7 35 TFSI (2nd Facelift)",new() {Brand="Audi",Series="Q7"});
    BrandWorkbook.EnsureRows(owner,[dated,undated]);
    var rows=BrandWorkbook.Read(BrandWorkbook.SourcePath(owner)).Rows;
    Assert(rows.Single(row=>row.Folder==dated.Folder).Years=="2009-2015");
    Assert(rows.Single(row=>row.Folder==undated.Folder).Years=="");
    return Task.CompletedTask;
});

Test("Brand workbook reconciles external rename, creation, deletion and merge",()=> {
    var owner=Directory.CreateDirectory(Path.Combine(Area(),"Audi")).FullName;
    string Folder(string name)=>Path.Combine(owner,name);
    const string before="Q7 (1st Facelift)", after="Q7 S-line (1st 2nd_Facelift)", donor="A4 donor", target="A4 target", retired="History";
    foreach (var name in new[]{before,donor,target,retired}) Directory.CreateDirectory(Folder(name));
    File.WriteAllText(Path.Combine(Folder(donor),"media.jpg"),"image");
    BrandWorkbook.EnsureRows(owner,[new(before,"Q7","1st","Facelift","","42 台"),
        new(donor,"A4","B8","","","7 台"),new(target,"A4","B9","","","61 台"),new(retired,"History","1st","","","2 台")]);
    var first=BrandWorkbook.Synchronize(owner,()=>[]);
    Assert(first.Folders.Length==4 && !first.FoldersChanged);
    Assert(BrandWorkbook.Synchronize(owner,()=>throw new Exception("Unchanged directory requested new rows")).Snapshot.Revision==first.Snapshot.Revision);

    Directory.Move(Folder(before),Folder(after));
    Directory.Move(Folder(retired),Path.Combine(Path.GetDirectoryName(owner)!,"Removed"));
    File.Move(Path.Combine(Folder(donor),"media.jpg"),Path.Combine(Folder(target),"media.jpg"));
    Directory.Delete(Folder(donor));
    Directory.CreateDirectory(Folder("RS Q8 (1st Facelift)"));
    var updated=BrandWorkbook.Synchronize(owner,()=>[]);
    Assert(updated.FoldersChanged && updated.Snapshot.Rows.Count==3);
    var preserved=updated.Snapshot.Rows.Single(row=>row.Folder==after);
    Assert(preserved.Series=="Q7" && preserved.Code=="1st" && preserved.Phase=="2nd Facelift");
    if (OperatingSystem.IsWindows()) Assert(preserved.WorldwideLimit=="42 台");
    Assert(updated.Snapshot.Rows.Single(row=>row.Folder==target).WorldwideLimit=="61 台");
    Assert(updated.Snapshot.Rows.Single(row=>row.Folder=="RS Q8 (1st Facelift)").Series=="RS Q8");
    Assert(File.ReadAllText(Path.Combine(Folder(target),"media.jpg"))=="image");
    using var document=DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Open(BrandWorkbook.SourcePath(owner),false);
    var sheets=document.WorkbookPart!.Workbook.Sheets!.Elements<DocumentFormat.OpenXml.Spreadsheet.Sheet>();
    var history=sheets.Single(sheet=>sheet.Name?.Value=="已移除目录");
    var historyPage=(DocumentFormat.OpenXml.Packaging.WorksheetPart)document.WorkbookPart.GetPartById(history.Id!);
    Assert(historyPage.Worksheet.InnerText.Contains("7 台") && historyPage.Worksheet.InnerText.Contains("2 台"));
    return Task.CompletedTask;
});

Test("Paste and archive retain the verified worldwide production limit",()=> {
    var car=PastedIdentity.Parse("""{"Brand":"Audi","Series":"A1","ProductionYears":"2019-2022","WorldwideLimit":125}""");
    Assert(car.WorldwideLimit=="125");
    var owner=Directory.CreateDirectory(Path.Combine(Area(),"Audi")).FullName;
    const string older="Q2 (1st)";
    const string added="A1 Limited Edition (2nd)";
    Directory.CreateDirectory(Path.Combine(owner,older));
    BrandWorkbook.EnsureRows(owner,[new(older)]);
    BrandWorkbook.Edit(owner,older,"code","1st","");
    Directory.CreateDirectory(Path.Combine(owner,added));
    var row=BrandModelRow.FromIdentity(added,car);
    BrandWorkbook.EnsureRows(owner,[row]);
    BrandWorkbook.EnsureRows(owner,[new(older,"Q2","1st","Facelift","2020-","900")]);
    var workbook=BrandWorkbook.Synchronize(owner,()=>[]).Snapshot.Rows;
    Assert(workbook.Select(item=>item.Folder).SequenceEqual(new[]{older,added}));
    Assert(workbook[0]==new BrandModelRow(older,"Q2"));
    Assert(workbook[1].WorldwideLimit=="125" && workbook[1].Years=="2019-2022");
    return Task.CompletedTask;
});

Test("Brand workbook preserves existing rows and rejects stale same-cell edits",async ()=> {
    var owner=Area();
    var workbook=BrandWorkbook.SourcePath(owner);
    BrandWorkbook.EnsureRows(owner,[new("车 A","S","G80","LCI","2024-2026"),new("Car B","B")]);
    var initial=BrandWorkbook.Read(workbook);
    Assert(initial.Rows.Count==2 && initial.Rows[0].WorldwideLimit=="");
    BrandWorkbook.EnsureRows(owner,[new("车 a","Should not replace"),new("Car C","C")]);
    Assert(BrandWorkbook.Read(workbook).Rows.Single(row=>row.Folder=="车 A").Series=="S");
    var added=BrandWorkbook.Edit(owner,"车 A","worldwideLimit","","1,000");
    Assert(added.Rows.Single(row=>row.Folder=="车 A").WorldwideLimit=="1,000");
    await Throws<IOException>(()=>Task.Run(()=>BrandWorkbook.Edit(owner,"车 A","worldwideLimit","","99")));
    BrandWorkbook.Edit(owner,"车 A","years","2024-2026","2024–2027");
    BrandWorkbook.Rename(owner,"车 A","车 01");
    var final=BrandWorkbook.Read(workbook).Rows.Single(row=>row.Folder=="车 01");
    Assert(final.Years=="2024–2027" && final.Code=="G80" && final.WorldwideLimit=="1,000");
    await Throws<IOException>(()=>Task.Run(()=>BrandWorkbook.CheckRename(owner,"车 01","Car B")));
    if(OperatingSystem.IsWindows())
    {
        using var locked=new FileStream(workbook,FileMode.Open,FileAccess.Read,FileShare.Read);
        await Throws<IOException>(()=>Task.Run(()=>BrandWorkbook.Edit(owner,"车 01","code","G80","G81")));
    }
    Assert(BrandWorkbook.Read(workbook).Rows.Single(row=>row.Folder=="车 01").Code=="G80");
});
Test("Workbook cache refreshes after an external change and keeps ten brands",()=> {
    var root=Area();var cache=new BrandCatalogCache(Area());var files=new List<string>();
    for(var i=0;i<11;i++)
    {
        var owner=Directory.CreateDirectory(Path.Combine(root,"Brand "+i)).FullName;
        BrandWorkbook.EnsureRows(owner,[new("Model","Series "+i)]);
        files.Add(BrandWorkbook.SourcePath(owner));
        if (i==10) _=BrandWorkbook.Read(files[0],cache);
        _=BrandWorkbook.Read(files[i],cache);
    }
    Assert(cache.Get(files[0],BrandWorkbook.Revision(files[0]))?.Count==1);
    Assert(cache.Get(files[1],BrandWorkbook.Revision(files[1])) is null);
    var before=BrandWorkbook.Read(files[10],cache);
    BrandWorkbook.Edit(Path.GetDirectoryName(files[10])!,"Model","series","Series 10","Changed");
    var after=BrandWorkbook.Read(files[10],cache);
    Assert(before.Revision!=after.Revision && after.Rows.Single().Series=="Changed");
    return Task.CompletedTask;
});
Test("Archive commits a workbook write intent only for a folder created by that job",async ()=> {
    var source=await Source(Area());
    var root=Area();var store=new StateStore(Area());var archive=new ArchiveService(store);
    var group=Group(source);
    var identity=new CarIdentity {Series="A4",Code="B9",Phase="Facelift",ProductionYears="2019-2024"};
    var job=await archive.PlanAsync(group,root,"Audi","A4 (B9 Facelift)",default,catalogIdentity:identity);
    Assert(store.PendingBrandCatalogWrites().Count==0);
    await archive.ExecuteAsync(job,default);
    var pending=store.PendingBrandCatalogWrites().Single();
    Assert(pending.JobId==job.Id && pending.Row.Code=="B9" && pending.Row.WorldwideLimit=="");
    var directory=Path.Combine(root,"Audi");
    BrandWorkbook.EnsureRows(directory,[pending.Row]);
    store.CompleteBrandCatalogWrite(pending.JobId);
    var second=Group(await Source(Area(),"another.jpg","other bytes"));
    await archive.ExecuteAsync(await archive.PlanAsync(second,root,"Audi",pending.Row.Folder,default,catalogIdentity:new() {Code="B10"}),default);
    Assert(store.PendingBrandCatalogWrites().Count==0 && BrandWorkbook.Read(BrandWorkbook.SourcePath(directory)).Rows.Single().Code=="B9");
});

Test("Numbered facelift uses underscore without changing generation-only facelift",()=> {
 Assert(NamingService.DefaultName(new(){Brand="Example",Series="Car",Generation="3rd",Phase="2nd Facelift"})=="Car (3rd 2nd_Facelift)");
 Assert(NamingService.DefaultName(new(){Brand="Example",Series="Car",Generation="3rd",Phase="Facelift"})=="Car (3rd Facelift)");
 Assert(NamingService.DefaultName(new(){Brand="Example",Series="Car",Generation="1st",Phase="1st_Facelift"})=="Car (1st 1st_Facelift)");
 return Task.CompletedTask;
});
Test("Default names use complete model and ordinal generation, never Body or a chassis fallback",()=> {
    Assert(NamingService.DefaultName(new() { Brand="Example",Series="A4",Variant="A4 Avant S-line",Body="Avant",Generation="5th Generation",Package="S-line",Code="B9",Phase="Facelift" })=="A4 Avant S-line (5th Facelift)");
    Assert(NamingService.DefaultName(new() { Series="S-Class",Code="W223" })=="S-Class");
    Assert(NamingService.DefaultName(new() { Series="Swift",Generation="5th",Phase="Pre-Facelift" })=="Swift (5th)"); return Task.CompletedTask;
});
Test("Category catalog exposes only physical archive endpoints and ignores learned names",async ()=> {
    var root=Area();var disk=Path.Combine(root,"Benz","S-Class (W223)");Directory.CreateDirectory(disk);
    var source=await Source(disk);var hash=await ArchiveService.HashAsync(source);
    var directories=Directory.GetDirectories(root,"*",SearchOption.AllDirectories).Order().ToArray();
    var catalog=CategoryCatalogService.Scan(root,[new("1","Mercedes-Benz","s-class (w223)"),new("2","Mercedes-Benz","E-Class (W214)"),new("3","Audi","S-Class (W223)")],new Dictionary<string,string> { ["Mercedes-Benz"]="Benz" });
    Assert(catalog.Items.Count==1 && catalog.Warnings.Count==0);
    var existing=catalog.Items.Single();Assert(existing.Exists && existing.BrandDirectory=="Benz" && existing.FolderName=="S-Class (W223)" && existing.TargetPath==disk);
    Assert(directories.SequenceEqual(Directory.GetDirectories(root,"*",SearchOption.AllDirectories).Order()) && await ArchiveService.HashAsync(source)==hash);
});
Test("Category suggestions match multiple keywords, case and whitespace, excluding non-existing targets",()=> {
    var items=new[] { new CategorySuggestion("Audi","A4 Avant (B9 Facelift)","a",true),new("Other","A4 Avant (B9 Facelift)","b",true),new("Benz","S-Class (W223)","c",false) };
    Assert(CategoryCatalogService.Match(items,"  a4   b9 FACELIFT ","Audi").Count==2);
    Assert(CategoryCatalogService.Match(items,"benz w223","").Count==0);
    Assert(CategoryCatalogService.Match(items,"absent","").Count==0 && CategoryCatalogService.Match(items,"  ","").Count==2);
    Assert(CategoryCatalogService.Match(items,"b9","").Count==2);return Task.CompletedTask;
});
Test("Category suggestions rank exact then prefix then substring, prefer current brand within rank, and cap at twenty",()=> {
    var items=new List<CategorySuggestion> { new("Audi","A4","1",true),new("Benz","A4","2",true),new("Benz","A4 Avant","3",true),new("Benz","Old A4","4",true) };
    var sorted=CategoryCatalogService.Match(items,"a4","Benz");Assert(sorted.Select(x=>x.TargetPath).SequenceEqual(new[] { "2","1","3","4" }));
    items.AddRange(Enumerable.Range(0,50).Select(i=>new CategorySuggestion("Audi","A4 "+i,"extra"+i,true)));
    Assert(CategoryCatalogService.Match(items,"a4","Audi",100).Count==20);return Task.CompletedTask;
});
Test("Category catalog switches roots without reusing old endpoints and ignores learned-only targets",()=> {
    var first=Area();var second=Area();Directory.CreateDirectory(Path.Combine(first,"Audi","A4"));Directory.CreateDirectory(Path.Combine(second,"Benz","S-Class"));
    var switched=CategoryCatalogService.Scan(second,[],new Dictionary<string,string>());
    Assert(switched.Items.Count==1 && switched.Items.Single().FolderName=="S-Class");
    var missing=Path.Combine(second,"not-created");
    var catalog=CategoryCatalogService.Scan(missing,[new("1","Audi","A4"),new("2","","unknown"),new("3","Audi","..\\escape")],new Dictionary<string,string>());
    Assert(catalog.Items.Count==0 && !Directory.Exists(missing));
    Assert(CategoryCatalogService.Scan("",[new("1","Audi","A4")],new Dictionary<string,string>()).Items.Count==0);return Task.CompletedTask;
});
Test("Applying an existing endpoint changes only selected group fields and creates no directory",()=> {
    var root=Area();var target=Path.Combine(root,"Benz","S-Class (W223)");
    Directory.CreateDirectory(target);
    var identity=new CarIdentity { Brand="Other",Series="Unknown" };var group=new PhotoGroup { Confirmed=identity,FolderName="before",TargetBrand="Other" };var other=new PhotoGroup { FolderName="untouched" };
    CategoryCatalogService.Apply(group,new("Benz","S-Class (W223)",target,true));
    Assert(group.FolderName=="S-Class (W223)" && group.TargetBrand=="Benz" && group.ManualName && group.PreviousFolderName=="before");
    Assert(ReferenceEquals(identity,group.Confirmed) && identity.Brand=="Other" && other.FolderName=="untouched" && Directory.Exists(target));return Task.CompletedTask;
});
Test("Category selection rejects working, archived, and invalid targets without partial changes",async ()=> {
    foreach(var group in new[] { new PhotoGroup { Archived=true },new PhotoGroup { TaskState=GroupTaskState.Running },new PhotoGroup { TaskState=GroupTaskState.Queued } })
        await Throws<InvalidOperationException>(()=>Task.Run(()=>CategoryCatalogService.Apply(group,new("Audi","A4","",true))));
    var editable=new PhotoGroup { FolderName="original",TargetBrand="Audi" };
    await Throws<ArgumentException>(()=>Task.Run(()=>CategoryCatalogService.Apply(editable,new("..","A4","",true))));
    await Throws<InvalidOperationException>(()=>Task.Run(()=>CategoryCatalogService.Apply(editable,new("Audi","Remembered-only","",false))));
    Assert(editable.FolderName=="original" && editable.TargetBrand=="Audi");
});
Test("Category scan supports cancellation and refreshes physical directory names",async ()=> {
    using var cancellation=new CancellationTokenSource();cancellation.Cancel();
    await Throws<OperationCanceledException>(()=>Task.Run(()=>CategoryCatalogService.Scan("",[new("1","Audi","A4")],new Dictionary<string,string>(),cancellation.Token)));
    var root=Area();Directory.CreateDirectory(Path.Combine(root,"Audi","Old name"));
    var before=CategoryCatalogService.Scan(root,[],new Dictionary<string,string>());
    Directory.Move(Path.Combine(root,"Audi","Old name"),Path.Combine(root,"Audi","New name"));
    var after=CategoryCatalogService.Scan(root,[],new Dictionary<string,string>());
    Assert(CategoryCatalogService.Match(before.Items,"old","").Count==1 && CategoryCatalogService.Match(after.Items,"old","").Count==0
        && CategoryCatalogService.Match(after.Items,"new","").Count==1);
});
Test("Legacy exact names no longer bypass new generation and display-only Body rules",()=> {
    var naming=new NamingService(); var state=new WorkspaceState(); var identity=new CarIdentity { Brand="Mercedes-Benz",Series="E-Class",Body="Estate",Code="S212" };
    state.Rules.Add(new() { Brand="Mercedes-Benz",From="Estate",To="Station Wagon" });
    Assert(naming.Suggest(identity,state,[]).Name=="E-Class ("+identity.Code+")");
    naming.Remember(identity,"Benz E-Class Estate AMG-Line (S212)",state);
    Assert(naming.Suggest(identity,state,[]).Name=="E-Class ("+identity.Code+")"); identity.Code="S214";
    Assert(naming.Suggest(identity,state,[]).Name=="E-Class ("+identity.Code+")"); state.Rules[0].Enabled=false;
    Assert(naming.Suggest(identity,state,[]).Name=="E-Class ("+identity.Code+")"); return Task.CompletedTask;
});
Test("Learning only generalizes explicit vocabulary substitutions",()=> {
    var naming=new NamingService(); Assert(naming.ProposeRule("E-Class Estate (S212)","E-Class Station Wagon (S212)","Benz")?.From=="Estate");
    Assert(naming.ProposeRule("S 500 (W223)","S 580 (W223)","Benz") is null); return Task.CompletedTask;
});
Test("Brand rules override global rules without recursive substitution",()=> {
    var state=new WorkspaceState(); state.Rules.Add(new() { From="Estate",To="Wagon" });
    state.Rules.Add(new() { Brand="Benz",From="Estate",To="Station Wagon" }); state.Rules.Add(new() { From="Station Wagon",To="Estate" });
    var naming=new NamingService(); Assert(naming.Suggest(new() { Brand="Benz",Series="E-Class",Variant="E-Class Estate",Body="Estate" },state,[]).Name=="E-Class Station Wagon"); return Task.CompletedTask;
});
Test("Windows invalid directory segments are rejected",async ()=> {
    foreach(var segment in new[] { "..","CON","NUL.txt","bad/name","bad\\name","bad.","" }) await Throws<ArgumentException>(()=>Task.Run(()=>NamingService.SafeSegment(segment)));
});
Test("Missing EXIF stays separate; timestamp gaps split groups",()=> {
    var time=DateTimeOffset.Now;
    var groups=GroupingService.Suggest(new[] { new Photo { Path="1.jpg",CapturedAt=time },new Photo { Path="2.jpg",CapturedAt=time.AddSeconds(10) },new Photo { Path="3.jpg",CapturedAt=time.AddMinutes(5) },new Photo { Path="4.jpg" } },90);
    Assert(groups.Count==3 && groups[0].Photos.Count==2); return Task.CompletedTask;
});
Test("Visual grouping cannot invent, duplicate or lose photos",()=> {
    var photos=new List<Photo> { new() { Path="1.jpg" },new() { Path="2.jpg" },new() { Path="3.jpg" } };
    var groups=GroupingService.FromVisual(photos,[[photos[0].Id,"invented",photos[0].Id],[photos[1].Id]]);
    Assert(groups.SelectMany(g=>g.Photos).Select(p=>p.Id).Distinct().Count()==3); Assert(groups.Sum(g=>g.Photos.Count)==3); return Task.CompletedTask;
});
Test("Mixed EXIF and missing dates produce a transitive stable ordering",()=> {
    var time=DateTimeOffset.Now; var photos=new[] { new Photo { Path="IMG_1.jpg",CapturedAt=time.AddDays(1) },new Photo { Path="IMG_3.jpg",CapturedAt=time },new Photo { Path="IMG_2.jpg" },new Photo { Path="IMG_10.jpg" } };
    var sorted=GroupingService.Sort(photos); Assert(sorted[0].Name=="IMG_3.jpg" && sorted[1].Name=="IMG_1.jpg" && sorted[2].Name=="IMG_2.jpg"); return Task.CompletedTask;
});
Test("SQLite persists suggestions separately from edited confirmation",()=> {
    var store=new StateStore(Area()); var state=new WorkspaceState { Groups=[new() { Suggestion=new() { Identity=new() { Series="S-Class" } },Confirmed=new() { Series="S 580" } }] };
    store.Save(state); var read=store.Load(); Assert(read.Groups[0].Suggestion!.Identity.Series=="S-Class" && read.Groups[0].Confirmed.Series=="S 580"); return Task.CompletedTask;
});
Test("Removing multiple imported and archived groups preserves their source photos and assets",async ()=> {
    var area=Area(); var sources=new[] { await Source(area,"first.jpg"),await Source(area,"second.jpg") };
    var assets=sources.Select(source=>new ImageAsset { OriginalPath=source }).ToList();
    var groups=assets.Select((asset,index)=> {
        var photo=new Photo { AssetId=asset.Id,Path=asset.OriginalPath,OriginalPath=asset.OriginalPath }; photo.Attach(asset);
        return new PhotoGroup { Photos=[photo],ImportBatchId=Guid.NewGuid().ToString("N"),Archived=index==1 };
    }).ToList();
    var store=new StateStore(Path.Combine(area,"db")); var state=new WorkspaceState { Assets=assets,Groups=groups };
    store.Save(state); state.Groups.Clear(); store.Save(state);
    var read=store.Load();
    Assert(sources.All(File.Exists) && read.Groups.Count==0 && assets.All(asset=>read.Assets.Any(item=>item.Id==asset.Id)));
});
Test("Archive and undo preserve all original bytes",async ()=> {
    var area=Area(); var source=await Source(area); var hash=await ArchiveService.HashAsync(source); var store=new StateStore(Path.Combine(area,"db")); var service=new ArchiveService(store);
    var job=await service.PlanAsync(Group(source),Path.Combine(area,"library"),"Audi","A4 (B9)",default); await service.ExecuteAsync(job,default);
    Assert(!File.Exists(source) && await ArchiveService.HashAsync(job.Entries[0].Destination)==hash); Assert(store.Jobs().Single().Status=="Completed");
    await service.UndoAsync(job,default); Assert(await ArchiveService.HashAsync(source)==hash && !File.Exists(job.Entries[0].Destination));
});
Test("Cross-volume archive and undo preserve SHA-256",async ()=> {
    var area=Area(); var source=await Source(area); var destinationRoot=Path.Combine(Environment.CurrentDirectory,"verification-output","cross-volume-"+Guid.NewGuid().ToString("N"));
    if(string.Equals(Path.GetPathRoot(source),Path.GetPathRoot(destinationRoot),StringComparison.OrdinalIgnoreCase)) { Console.WriteLine("  Cross-volume environment unavailable; ordinary copy/verify/move covered separately."); return; }
    var hash=await ArchiveService.HashAsync(source); var service=new ArchiveService(new StateStore(Path.Combine(area,"db")));
    var job=await service.PlanAsync(Group(source),destinationRoot,"Audi","A4",default); await service.ExecuteAsync(job,default);
    Assert(await ArchiveService.HashAsync(job.Entries[0].Destination)==hash && !File.Exists(source)); await service.UndoAsync(job,default); Assert(await ArchiveService.HashAsync(source)==hash);
});
Test("Partially completed multi-photo jobs can be safely undone",async ()=> {
    var area=Area(); var first=await Source(area,"first.jpg"); var second=await Source(area,"second.jpg","second contents"); var store=new StateStore(Path.Combine(area,"db")); var service=new ArchiveService(store);
    var group=Group(first); group.Photos.Add(new() { Path=second,OriginalPath=second }); var job=await service.PlanAsync(group,Path.Combine(area,"library"),"Audi","A4",default);
    Directory.CreateDirectory(Path.GetDirectoryName(job.Entries[1].Destination)!); await File.WriteAllTextAsync(job.Entries[1].Destination,"racing file");
    await Throws<IOException>(()=>service.ExecuteAsync(job,default)); Assert(!File.Exists(first) && File.Exists(second)); await service.UndoAsync(store.Jobs().First(j=>j.Id==job.Id),default);
    Assert(File.Exists(first) && File.Exists(second) && await File.ReadAllTextAsync(job.Entries[1].Destination)=="racing file");
});
Test("Same filename with different contents receives a suffix",async ()=> {
    var area=Area(); var source=await Source(area); var directory=Path.Combine(area,"library","Audi","A4"); Directory.CreateDirectory(directory); await File.WriteAllTextAsync(Path.Combine(directory,"photo.jpg"),"other");
    var service=new ArchiveService(new StateStore(Path.Combine(area,"db"))); var job=await service.PlanAsync(Group(source),Path.Combine(area,"library"),"Audi","A4",default);
    Assert(job.Entries[0].Destination.EndsWith("photo (2).jpg")); await service.ExecuteAsync(job,default); Assert(await File.ReadAllTextAsync(Path.Combine(directory,"photo.jpg"))=="other");
});
Test("Identical contents at destination reject the group before moving",async ()=> {
    var area=Area(); var source=await Source(area); var directory=Path.Combine(area,"library","Audi","A4"); Directory.CreateDirectory(directory); File.Copy(source,Path.Combine(directory,"photo.jpg"));
    var service=new ArchiveService(new StateStore(Path.Combine(area,"db"))); await Throws<IOException>(()=>service.PlanAsync(Group(source),Path.Combine(area,"library"),"Audi","A4",default)); Assert(File.Exists(source));
});
Test("Source modified after planning is retained",async ()=> {
    var area=Area(); var source=await Source(area); var store=new StateStore(Path.Combine(area,"db")); var service=new ArchiveService(store);
    var job=await service.PlanAsync(Group(source),Path.Combine(area,"library"),"Audi","A4",default); await File.WriteAllTextAsync(source,"modified");
    await Throws<IOException>(()=>service.ExecuteAsync(job,default)); Assert(File.Exists(source) && !File.Exists(job.Entries[0].Destination) && store.Jobs().Single().Status=="Interrupted");
});
Test("Locked source produces a recoverable interruption",async ()=> {
    var area=Area(); var source=await Source(area); var store=new StateStore(Path.Combine(area,"db")); var service=new ArchiveService(store);
    var job=await service.PlanAsync(Group(source),Path.Combine(area,"library"),"Audi","A4",default);
    using(var locked=new FileStream(source,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) await Throws<IOException>(()=>service.ExecuteAsync(job,default));
    Assert(File.Exists(source)); await service.ExecuteAsync(store.Jobs().Single(),default); Assert(!File.Exists(source));
});
Test("Recovery handles a partial copy without deleting the source early",async ()=> {
    var area=Area(); var source=await Source(area); var store=new StateStore(Path.Combine(area,"db")); var service=new ArchiveService(store);
    var job=await service.PlanAsync(Group(source),Path.Combine(area,"library"),"Audi","A4",default); var e=job.Entries[0]; Directory.CreateDirectory(Path.GetDirectoryName(e.Destination)!); await File.WriteAllTextAsync(e.Temp,"partial"); e.Stage="Copying"; store.SaveJob(job);
    await service.ExecuteAsync(store.Jobs().Single(),default); Assert(!File.Exists(source) && await File.ReadAllTextAsync(e.Destination)=="original photo bytes");
});
Test("Recovery handles a crash after publication but before source deletion",async ()=> {
    var area=Area(); var source=await Source(area); var store=new StateStore(Path.Combine(area,"db")); var service=new ArchiveService(store);
    var job=await service.PlanAsync(Group(source),Path.Combine(area,"library"),"Audi","A4",default); var e=job.Entries[0]; Directory.CreateDirectory(Path.GetDirectoryName(e.Destination)!); File.Copy(source,e.Destination); e.Stage="Verified"; store.SaveJob(job);
    await service.ExecuteAsync(store.Jobs().Single(),default); Assert(!File.Exists(source) && File.Exists(e.Destination));
});
Test("Tampered destination never causes source deletion during recovery",async ()=> {
    var area=Area(); var source=await Source(area); var store=new StateStore(Path.Combine(area,"db")); var service=new ArchiveService(store);
    var job=await service.PlanAsync(Group(source),Path.Combine(area,"library"),"Audi","A4",default); var e=job.Entries[0]; Directory.CreateDirectory(Path.GetDirectoryName(e.Destination)!); await File.WriteAllTextAsync(e.Destination,"tampered"); e.Stage="Published"; store.SaveJob(job);
    await Throws<IOException>(()=>service.ExecuteAsync(store.Jobs().Single(),default)); Assert(File.Exists(source));
});
Test("Undo refuses to overwrite a re-created source",async ()=> {
    var area=Area(); var source=await Source(area); var service=new ArchiveService(new StateStore(Path.Combine(area,"db"))); var job=await service.PlanAsync(Group(source),Path.Combine(area,"library"),"Audi","A4",default); await service.ExecuteAsync(job,default);
    await File.WriteAllTextAsync(source,"new file"); await Throws<IOException>(()=>service.UndoAsync(job,default)); Assert(await File.ReadAllTextAsync(source)=="new file" && File.Exists(job.Entries[0].Destination));
});
Test("Cancellation retains source and leaves a resumable journal",async ()=> {
    var area=Area(); var source=await Source(area); var store=new StateStore(Path.Combine(area,"db")); var service=new ArchiveService(store); var job=await service.PlanAsync(Group(source),Path.Combine(area,"library"),"Audi","A4",default);
    using var cts=new CancellationTokenSource(); cts.Cancel(); await Throws<OperationCanceledException>(()=>service.ExecuteAsync(job,cts.Token)); Assert(File.Exists(source) && store.Jobs().Single().Status=="Pending");
    await service.ExecuteAsync(store.Jobs().Single(),default); Assert(!File.Exists(source));
});
Test("Forged model citations do not count as web verification",()=> {
    var content=JsonSerializer.Serialize(new RecognitionResult { Identity=new() { Brand="Audi" },Queries=["fabricated"],Sources=[new("fake","https://example.com","fake")] });
    using var doc=JsonDocument.Parse(JsonSerializer.Serialize(new { steps=new[] { new { type="model_output",content=new[] { new { type="text",text=content } } } } }));
    var result=GeminiService.ParseRecognition(doc.RootElement,"test"); Assert(!result.Grounded && result.Queries.Count==0 && result.Sources.Count==0); return Task.CompletedTask;
});
Test("Real tool queries plus annotated sources count as grounded",()=> {
    var text=JsonSerializer.Serialize(new RecognitionResult { Identity=new() { Brand="Audi",Code="B9" },Research="verified" });
    var body=new { steps=new object[] { new { type="google_search_call",arguments=new { queries=new[] { "Audi B9 facelift" } } },new { type="model_output",content=new[] { new { type="text",text,annotations=new[] { new { type="url_citation",url="https://www.audi-mediacenter.com/",title="Audi",start_index=0,end_index=5 } } } } } },usage=new { total_input_tokens=123,total_output_tokens=45 } };
    using var doc=JsonDocument.Parse(JsonSerializer.Serialize(body)); var result=GeminiService.ParseRecognition(doc.RootElement,"test"); Assert(result.Grounded && result.Sources.Count==1 && result.InputTokens==123); return Task.CompletedTask;
});
Test("Conflict remains unverified even with citations",()=> {
    var text=JsonSerializer.Serialize(new RecognitionResult { Conflict=true });
    var body=new { steps=new object[] { new { type="google_search_call",arguments=new { queries=new[] { "query" } } },new { type="model_output",content=new[] { new { type="text",text,annotations=new[] { new { type="url_citation",url="https://example.com",start_index=0,end_index=1 } } } } } } };
    using var doc=JsonDocument.Parse(JsonSerializer.Serialize(body)); Assert(!GeminiService.ParseRecognition(doc.RootElement,"test").Grounded); return Task.CompletedTask;
});
Test("Body style is kept only when present in the official complete model name",()=> {
    RecognitionResult Parse(string body,string officialName) {
        var text=JsonSerializer.Serialize(new RecognitionResult { Identity=new() { Brand="Audi",Series="A4",Body=body,OfficialName=officialName } });
        using var doc=JsonDocument.Parse(JsonSerializer.Serialize(new { steps=new[] { new { type="model_output",content=new[] { new { type="text",text } } } } }));
        return GeminiService.ParseRecognition(doc.RootElement,"test");
    }
    Assert(Parse("Avant","Audi A4 Avant").Identity.Body=="Avant");
    Assert(Parse("SUV","Audi Q5").Identity.Body=="");
    Assert(Parse("van","Advanced").Identity.Body=="");
    Assert(Parse("Estate","").Identity.Body=="");
    return Task.CompletedTask;
});
Test("HTTP rate limits and permission errors do not retry or move anything",async ()=> {
    foreach(var status in new[] { HttpStatusCode.TooManyRequests,HttpStatusCode.Forbidden,HttpStatusCode.NotFound })
    { var calls=0; using var client=new HttpClient(new FakeHandler(_=>new(status) { Content=new StringContent("sensitive raw error") })); var service=new GeminiService(client,new FakeImages(),()=>"test-key",()=>calls++);
      await Throws<IOException>(()=>service.RecognizeAsync([new Photo()],new(),false,default)); Assert(calls==1); }
});
Test("Network failures and malformed responses surface without an automatic retry",async ()=> {
    var count=0; using(var client=new HttpClient(new FakeHandler(_=> { count++; throw new HttpRequestException("network failure"); })))
    { var service=new GeminiService(client,new FakeImages(),()=>"test-key",()=>{}); await Throws<IOException>(()=>service.RecognizeAsync([new Photo()],new(),false,default)); Assert(count==1); }
    using(var client=new HttpClient(new FakeHandler(_=>new(HttpStatusCode.OK) { Content=new StringContent("not json") })))
    { var service=new GeminiService(client,new FakeImages(),()=>"test-key",()=>{}); await Throws<InvalidDataException>(()=>service.RecognizeAsync([new Photo()],new(),false,default)); }
});
Test("Requests include real search tool, image data, revision and no stored interaction",async ()=> {
    var seen=false; using var client=new HttpClient(new FakeHandler(request=> {
        var body=request.Content!.ReadAsStringAsync().GetAwaiter().GetResult(); using var json=JsonDocument.Parse(body);
        Assert(request.Headers.Contains("Api-Revision") && request.Headers.Contains("x-goog-api-key")); Assert(!json.RootElement.GetProperty("store").GetBoolean());
        Assert(json.RootElement.GetProperty("tools")[0].GetProperty("type").GetString()=="google_search"); Assert(body.Contains("image/jpeg")); seen=true;
        return new(HttpStatusCode.OK) { Content=new StringContent("{\"steps\":[{\"type\":\"model_output\",\"content\":[{\"type\":\"text\",\"text\":\"{\\\"identity\\\":{\\\"brand\\\":\\\"Audi\\\"}}\"}]}]}") };
    }));
    var service=new GeminiService(client,new FakeImages(),()=>"test-key",()=>{}); var result=await service.RecognizeAsync([new Photo()],new() {Search=SearchPreference.Grounded},false,default); Assert(seen && !result.Grounded);
});
PhotoLifecycleTests.Register(Test);
V2Tests.Register(Test);
Test("Archive detects renamed duplicates, supports recycle selection, and never alters existing copies",async ()=>{
    var area=Area();var root=Path.Combine(area,"library");var target=Path.Combine(root,"Audi","A4");Directory.CreateDirectory(target);
    var existing=await Source(target,"existing.mp4","same-video-content");
    var original=await Source(area,"different-name.mp4","same-video-content");
    var store=new StateStore(Path.Combine(area,"db"));var service=new ArchiveService(store);
    var group=Group(original);var calls=0;
    await Throws<OperationCanceledException>(()=>service.PlanAsync(group,root,"Audi","A4",default,
        decide:(item,_)=>{Assert(item.Existing==existing);return Task.FromResult(ArchiveDuplicateChoice.Cancel);}));
    Assert(File.Exists(original) && store.Jobs().Count==0);
    var recycled=await service.PlanAsync(group,root,"Audi","A4",default,decide:(_,_)=>Task.FromResult(ArchiveDuplicateChoice.Recycle),
        recycle:(items,_)=>{Assert(items.Single().Source==original && items.Single().Existing==existing);calls++;return Task.CompletedTask;});
    Assert(calls==1 && recycled.Entries.Count==0 && store.Jobs().Count==0);
    await Source(target,"different-name.mp4","unrelated-content");
    var move=await service.PlanAsync(group,root,"Audi","A4",default,decide:(_,_)=>Task.FromResult(ArchiveDuplicateChoice.Move));
    Assert(Path.GetFileName(move.Entries.Single().Destination)=="different-name (2).mp4");
    await service.ExecuteAsync(move,default);
    Assert(!File.Exists(original) && await File.ReadAllTextAsync(existing)=="same-video-content");
});
ProviderTests.Register(Test);
RecognitionStrengthTests.Register(Test);
NamingTests.Register(Test);
BuiltInNamingTests.Register(Test);
UploadSelectionTests.Register(Test);
V121Tests.Register(Test);
V122Tests.Register(Test);
V123Tests.Register(Test);
Release123Tests.Register(Test);
CategorySearchTests.Register(Test);
UsabilityTests.Register(Test);
InteractionTests.Register(Test);
TokenOptimizationTests.Register(Test);
VerificationTests.Register(Test);
LocalLearningTests.Register(Test);
PortableDataTests.Register(Test);
ReleaseUpdateTests.Register(Test);
var failures=0; var started=DateTimeOffset.Now;
foreach(var test in tests) { try { await test.Test(); Console.WriteLine("PASS "+test.Name); } catch(Exception e) { failures++; Console.WriteLine("FAIL "+test.Name+"\n"+e); } }
Console.WriteLine($"{tests.Count-failures}/{tests.Count} passed in {(DateTimeOffset.Now-started).TotalSeconds:F2}s. Fixtures: {temp}");
Environment.ExitCode=failures==0?0:1;

sealed class FakeHandler(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler
{ protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct) => Task.FromResult(respond(request)); }
sealed class FakeImages:IPhotoService
{
    public Task<Photo> ImportAsync(string path,CancellationToken ct) => Task.FromResult(new Photo { Path=path });
    public Task<byte[]> AnalysisJpegAsync(Photo photo,int longestEdge,CancellationToken ct) => Task.FromResult(new byte[] { 1,2,3 });
}
