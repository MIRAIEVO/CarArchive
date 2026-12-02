"""Refresh redistributable geographic data and matching manufacturer artwork at development time."""
import concurrent.futures, csv, io, json, pathlib, re, subprocess, sys, tempfile, zipfile, unicodedata
base = pathlib.Path(__file__).resolve().parent
geo = base / "Geo"
logos = base / "Web" / "logos"
geo.mkdir(exist_ok=True)
logos.mkdir(parents=True, exist_ok=True)
def fetch(url):
    return subprocess.check_output(["curl.exe","--fail","--silent","--show-error","--location","--retry","2","--max-time","50",url])
def key(s):
    return re.sub("[^a-z0-9]", "",unicodedata.normalize("NFKD",s).lower())
def save(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False,separators=(",",":")),encoding="utf-8")
natural="https://raw.githubusercontent.com/nvkelso/natural-earth-vector/master/geojson/ne_110m_admin_0_countries.geojson"
countries=[]
for f in json.loads(fetch(natural))["features"]:
    p=f["properties"]; geom=f["geometry"]
    code=p["ISO_A2_EH"]
    polys=geom["coordinates"] if geom["type"]=="MultiPolygon" else [geom["coordinates"]]
    for poly in polys:
        countries.append(dict(code=code,name=p.get("NAME_ZH") or p["ADMIN"],rings=[[[round(x,3),round(y,3)] for x,y in ring] for ring in poly]))
save(geo/"countries.json",countries)
cities=[]
with zipfile.ZipFile(io.BytesIO(fetch("https://download.geonames.org/export/dump/cities15000.zip"))) as z:
    for line in z.read("cities15000.txt").decode().splitlines():
        r=line.split("\t");cities.append([r[8],r[1],round(float(r[4]),4),round(float(r[5]),4)])
save(geo/"cities.json",cities)
index_url="https://raw.githubusercontent.com/filippofilip95/car-logos-dataset/v2.8.0/logos/data.json"
index=json.loads(fetch(index_url))
lookup={key(v):x for x in index for v in (x["name"],x["slug"])}
aliases={"mercedesmaybach":"maybach","gactrumpchi":"trumpchi","zxauto":"zhongxing","ds":"dsautomobiles","li auto":"lixiang"}
names=sorted(p.name for p in pathlib.Path(sys.argv[1]).iterdir() if p.is_dir())
logo_index=logos/"index.json"
prior=json.loads(logo_index.read_text(encoding="utf-8")) if logo_index.exists() else {}
def logo(name):
    if name in prior:
        return name,prior[name]
    slug=key(name);entry=lookup.get(slug) or lookup.get(aliases.get(slug,""))
    if not entry:return (name,None)
    file=entry["slug"]+".png";dest=logos/file
    if not dest.exists():
        url="https://raw.githubusercontent.com/filippofilip95/car-logos-dataset/v2.8.0/logos/thumb/"+file
        try:
            data=fetch(url)
            if data.startswith(b"\x89PNG"):dest.write_bytes(data)
        except subprocess.CalledProcessError: pass
    return (name,{"file":file,"source":entry["image"]["source"]} if dest.exists() else None)
with concurrent.futures.ThreadPoolExecutor(max_workers=8) as pool:
    records=dict(pool.map(logo,names))
save(logo_index,{**prior,**records})
print(len(countries),"country polygons,",len(cities),"cities,",sum(bool(x) for x in records.values()),"/",len(names),"brand images")