"""Fill exact brand associations from Wikidata P154. Download raster thumbnails only."""
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.parse import urlencode
import html,json,re,subprocess
web=Path(__file__).resolve().parent/"Web"/"logos"
index=json.loads((web/"index.json").read_text(encoding="utf-8"))
def get(url):
    return subprocess.check_output(["curl.exe","-sLf","--max-time","20","-A","CarArchive/2.0 local offline brand gallery",url],stderr=subprocess.DEVNULL)
def api(site,**params):
    return json.loads(get("https://"+site+"/w/api.php?"+urlencode(dict(action="query",format="json")|params)))
def wiki_items(mapping):
    """Use explicit article titles, keeping redirects, not approximate search."""
    q=api("en.wikipedia.org",prop="pageprops",ppprop="wikibase_item",redirects=1,titles="|".join(mapping.values()))["query"]
    resolved={r["from"]:r["to"] for r in q.get("normalized",[])+q.get("redirects",[])}
    pages={p["title"]:p.get("pageprops",{}).get("wikibase_item") for p in q["pages"].values()}
    for n,title in mapping.items():
        for _ in range(4):title=resolved.get(title,title)
        if pages.get(title):yield n,pages[title]
def add(pair):
    n,qid=pair
    try:
        claims=api("www.wikidata.org",action="wbgetclaims",entity=qid,property="P154")["claims"].get("P154",[])
        valid=[c for c in claims if c["rank"]!="deprecated" and c["mainsnak"].get("datavalue")]
        if not valid:return
        c=next((c for c in valid if c["rank"]=="preferred"),valid[-1]);name=c["mainsnak"]["datavalue"]["value"]
        page=next(iter(api("commons.wikimedia.org",titles="File:"+name,prop="imageinfo",iiprop="url|extmetadata",iiurlwidth=250)["query"]["pages"].values()))
        i=page["imageinfo"][0];u=i.get("thumburl",i["url"]);d=get(u)
        ext=".png" if d.startswith(b"\x89PNG") else ".jpg" if d.startswith(b"\xff\xd8") else ""
        if not ext:return
        def meta(k):return html.unescape(re.sub("<[^>]+>","",i.get("extmetadata",{}).get(k,{}).get("value","")))
        file=qid+ext
        (web/file).write_bytes(d)
        return n,dict(file=file,source=i["descriptionurl"],license=meta("LicenseShortName"),credit=meta("Artist"),entity=qid)
    except Exception:return
mapping={"AEC":"Associated Equipment Company","Afeela":"Afeela","AIM":"AIM (company)","Applied EV":"Applied EV","Austin-Healey":"Austin-Healey","Beijing":"Beijing (marque)","Birkin":"Birkin Cars","Can-Am":"Can-Am motorcycles","Ciimo":"Ciimo","DFSK":"DFSK Motor","Dethleffs":"Dethleffs","Ducati":"Ducati Motor Holding S.p.A.","Eunos":"Eunos (marque)","Firefly":"Firefly (marque)","Glydways":"Glydways","HWA":"HWA AG","Harley-Davidson":"Harley-Davidson","Hitachi":"Hitachi","Hobby":"Hobby-Wohnwagenwerk","Hodaka":"Hodaka","Jayco":"Jayco, Inc.","Jinbei":"Jinbei (marque)","KATO":"Kato Works","Kawasaki":"Kawasaki Motors","Kobelco":"Kobelco Construction Machinery","Komatsu":"Komatsu Limited","MV Agusta":"MV Agusta","Matra":"Matra Automobiles","Mitsubishi Fuso":"Mitsubishi Fuso Truck and Bus Corporation","Navya":"Navya (company)","Neoplan":"Neoplan","Prince":"Prince Motor Company","Rising Auto":"Rising Auto","SCSK":"SCSK","Shanghai Maple":"Shanghai Maple","Shelby":"Shelby American","Sunwin":"Sunwin Bus","Superformance":"Superformance","Tadano":"Tadano Limited","Thomas Built Buses":"Thomas Built Buses","Tommykaira":"Tommykaira","Toyoda Gosei":"Toyoda Gosei","UD Trucks":"UD Trucks","Vanden Plas":"Vanden Plas","Wanxiang":"Wanxiang","Wuyang":"Wuyang-Honda","Yamaha":"Yamaha Motor Company","ZX Auto":"ZX Auto"}
pairs=list(wiki_items({n:t for n,t in mapping.items() if not index.get(n)}))
with ThreadPoolExecutor(max_workers=5) as pool:
    for result in pool.map(add,pairs):
        if result:index[result[0]]=result[1]
(web/"index.json").write_text(json.dumps(index,ensure_ascii=False,separators=(",",":")),encoding="utf-8")
print(sum(bool(x) for x in index.values()),"verified brand records")