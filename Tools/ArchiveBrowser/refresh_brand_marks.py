"""Refresh the offline transparent logo catalogue against an archive's actual directory names."""
import argparse
from collections import Counter, deque
from concurrent.futures import ThreadPoolExecutor
from html.parser import HTMLParser
from io import BytesIO
import json
from pathlib import Path
import re
import subprocess
import unicodedata
from urllib.parse import urljoin, urlsplit
from xml.etree import ElementTree

from PIL import Image, ImageOps

ASSETS=Path(__file__).parent/"Web"/"logos"
CATALOGUE="https://raw.githubusercontent.com/filippofilip95/car-logos-dataset/v2.8.0/logos"
SIMPLE="https://raw.githubusercontent.com/simple-icons/simple-icons/develop/icons/"
# Selected manufacturer sites. The HTML on these pages supplies the current mark.
SITES={
 "Toyota Auto Body":"https://www.toyota-body.co.jp/","Yanmar":"https://www.yanmar.com/global/",
 "Vespa":"https://www.vespa.com/","Vanderhall":"https://vanderhallusa.com/",
 "ADILITY":"https://adility.co.jp/","AIM":"https://www.aim-info.co.jp/","Applied EV":"https://www.appliedev.com/",
 "AtoZ":"https://atozcamp.com/","Beck":"https://www.beckspeedster.com/","Beijing":"https://www.beijingauto.com.cn/",
 "Bronx":"https://www.bronx-cycles.com/","Can-Am":"https://can-am.brp.com/","DeLorean":"https://delorean.com/",
 "Dethleffs":"https://www.dethleffs.de/","DFSK":"https://www.dfsk.com/","DS Automobiles":"https://www.dsautomobiles.com/",
 "Ducati":"https://www.ducati.com/","EV Motors Japan":"https://evm-j.com/","Firefly":"https://www.firefly.world/",
 "FUTURE":"https://futuremobility.jp/","GAC":"https://www.gacgroup.com/","Glydways":"https://www.glydways.com/",
 "Harley-Davidson":"https://www.harley-davidson.com/","Hitachi":"https://www.hitachicm.com/global/en/",
 "Hobby":"https://www.hobby-caravan.de/","HW ELECTRO":"https://www.hwelectro.co.jp/","HWA":"https://www.hwaag.com/",
 "Jayco":"https://www.jayco.com/","JEMY":"https://jemy.jp/","Jinbei":"https://www.jinbei-auto.com/",
 "KATO":"https://www.kato-works.co.jp/","Kawasaki":"https://www.kawasaki-motors.com/","Kobelco":"https://www.kobelco-kenki.co.jp/",
 "Kode":"https://www.kenokuyamadesign.com/","Komatsu":"https://www.komatsu.jp/","Kubota":"https://www.kubota.com/",
 "Mitsubishi Fuso":"https://www.mitsubishi-fuso.com/","Modellista":"https://www.modellista.co.jp/",
 "Morita":"https://www.morita-g.co.jp/","MV Agusta":"https://www.mvagusta.com/",
 "Navya":"https://www.navya.tech/","Neoplan":"https://www.neoplan.com/","NUTS RV":"https://nutsrv.co.jp/",
 "PIX Moving":"https://www.pixmoving.com/","Renoca":"https://www.flexnet.co.jp/renoca/",
 "Rising Auto":"https://www.risingauto.com/","SCSK":"https://www.scsk.jp/","Shelby":"https://www.shelby.com/",
 "Sumitomo":"https://www.sumitomokenki.com/","Superformance":"https://www.superformance.com/",
 "Tadano":"https://www.tadano.com/","Thinktogether":"https://thinktogether.jp/",
 "Thomas Built Buses":"https://thomasbuiltbuses.com/","TIER IV":"https://tier4.jp/",
 "Toyoda Gosei":"https://www.toyoda-gosei.co.jp/","UD Trucks":"https://www.udtrucks.com/",
 "VANTECH":"https://www.vantech.jp/","Wanxiang":"https://www.wanxiang.com/",
 "Wuyang":"https://www.wuyang-honda.com/","Yamaha":"https://global.yamaha-motor.com/",
 "ZX Auto":"https://www.zxauto.com.cn/",
 "BMW":"https://www.bmw.com/en/index.html","Alpina":"https://www.bmwalpina.com/",
 "Jaguar":"https://www.jaguar.com/","Mazda":"https://www.mazda.com/",
 "Honda":"https://global.honda/en/","Bentley":"https://www.bentleymotors.com/",
 "Audi":"https://www.audi.com/","Nissan":"https://www.nissan-global.com/EN/",
 "Porsche":"https://www.porsche.com/","Volkswagen":"https://www.volkswagen-newsroom.com/"
}
MODERN={"BMW","Alpina","Jaguar","Mazda","Honda","Bentley","Audi","Nissan","Porsche","Volkswagen"}
ALIASES={"delorean":"dmc","gac":"gacgroup","dsautomobiles":"ds","gactrumpchi":"trumpchi"}
CURATED={
 "evgenesis":("https://ev-genesis.co.jp/wp-content/uploads/2025/09/EVGlogoOrWh.png","https://ev-genesis.co.jp/","original"),
 "honda":("https://global.honda/content/dam/site/global-en/newsroom-new/cq_img/news/2026/01/c260113eng/web/c260113_001L.jpg","https://global.honda/en/newsroom/news/2026/c260113eng.html","monochrome"),
 "lexus":("https://www.lexus.eu/","https://www.lexus.eu/","inline logo"),
}
RESERVE_BRANDS=(
 "ABT","AC","Arcfox","Aspark","Audi Sport","BMW M","Aurus","BAC","Bertone","Carlsson","DAF","DKW","DeSoto","Ginetta","Gumpert","Horch","Hispano Suiza","Czinger","Donkervoort","Bizzarrini","9ff","Aixam","Autobacs","Geometry","Alvis","Auburn","Edsel","Byton","Dartz","Canoo",
 "Aion","Aiways","AMC","Ariel","Ascari","Austin","Autobianchi","Borgward","BSA","Buick","Caterpillar",
 "Century","CFMoto","Cupra","Dacia","Daewoo","De Tomaso","Duesenberg","Eagle","Faraday Future","Freightliner",
 "GAC Aion","GAZ","Genesis","Geo","Hennessey","Holden","Hudson","Husqvarna","Indian Motorcycle","Ineos",
 "Infiniti","International","Irizar","Italdesign","Jensen","Karma","Kenworth","KTM","Lada","Lagonda",
 "Lancia","LEVC","Lincoln","London EV Company","Lucid","Mack","Mahindra","MAN","Marcos","McLaren",
 "Moskvitch","NSU","Oldsmobile","Packard","Panoz","Perodua","Peterbilt","Pininfarina","Polestar","Pontiac",
 "Proton","Reliant","Rimac","Rivian","RUF","Saleen","Saturn","Scania","Scion","SEAT","Singer",
 "Studebaker","Talbot","Tata","Tatra","Triumph","TVR","Vauxhall","Vector","Venturi","VinFast","Voyah",
 "Wartburg","Western Star","Wiesmann","Zastava","ZIL","Zotye","Aprilia","Benelli","Bajaj","Royal Enfield",
 "Fangchengbao","Avatr","Changan Nevo","Exeed","Jetour","Livan","Luxgen","M-Hero","Omoda",
 "Ora","Jaecoo","Jetta","Maxus","Bestune","Forthing","Aito","Skywell","Seres","Hozon","Neta","Smart"
)
SIMPLE_MARKS={"Yamaha":"yamahamotor","Ducati":"ducati","Harley-Davidson":"harleydavidson",
 "Kawasaki":"kawasaki","Kubota":"kubota","Hitachi":"hitachi","DS Automobiles":"dsautomobiles"}

def key(name):
    return re.sub(r"[^a-z0-9]","",unicodedata.normalize("NFKD",name).lower())

def fetch(url):
    if not url.startswith(("https://","http://")):
        raise ValueError("Unsupported resource URL")
    result=subprocess.run(["curl.exe","-fLsS","--connect-timeout","4","--max-time","9",
        "--max-filesize","5500000","-A","Mozilla/5.0",url],capture_output=True)
    if result.returncode:
        raise OSError(url)
    return result.stdout

class Discovery(HTMLParser):
    def __init__(self):
        super().__init__()
        self.assets=[]
    def handle_starttag(self,tag,attrs):
        attrs=dict(attrs)
        if tag=="link":
            rel=(attrs.get("rel") or "").lower()
            if "icon" in rel and attrs.get("href"):
                self.assets.append((3 if "apple" in rel else 2,attrs["href"],"site icon"))
        if tag=="img":
            tokens=" ".join((attrs.get(k) or "") for k in ("class","id","alt","src","data-src")).lower()
            url=attrs.get("src") or attrs.get("data-src")
            if url and re.search(r"logo|logotype|wordmark|brandmark",tokens) and not re.search(r"partner|dealer|instagram|youtube|facebook|linkedin|footer|payment|affiliate",tokens):
                self.assets.append((10+(url.lower().endswith(".svg")),url,"site wordmark"))

def official_assets(page, wordmark_only=False):
    try:
        parser=Discovery()
        parser.feed(fetch(page).decode("utf-8","replace"))
    except Exception:
        return
    links=set()
    for _, relative, kind in sorted(parser.assets,key=lambda item:-item[0]):
        if wordmark_only and kind!="site wordmark":
            continue
        url=urljoin(page,relative)
        if url in links or not url.startswith(("https://","http://")):
            continue
        links.add(url)
        if len(links)>6:
            break
        yield url,kind
    if not wordmark_only:
        yield urljoin(page,"/favicon.ico"),"site icon"

def clean_svg(data):
    root=ElementTree.fromstring(data)
    if root.tag.rsplit("}",1)[-1]!="svg":
        raise ValueError("Not an SVG")
    for item in root.iter():
        tag=item.tag.rsplit("}",1)[-1]
        if tag in {"script","foreignObject","image","iframe"}:
            raise ValueError("SVG contains embedded content")
        if tag=="style":
            text=item.text or ""
            if re.search(r"@import|url\(\s*['\"]?(?!#)",text,re.I):
                raise ValueError("SVG contains a remote stylesheet reference")
        for name,value in item.attrib.items():
            attr=name.lower().rsplit("}",1)[-1]
            if attr.startswith("on") or attr=="href" and not value.startswith("#"):
                raise ValueError("SVG contains a remote reference")
    return ".svg",data

def normalise(data):
    try:
        source=Image.open(BytesIO(data))
    except OSError:
        return clean_svg(data)
    image=ImageOps.exif_transpose(source).convert("RGBA")
    if min(image.size)<16:
        raise ValueError("Unusable icon size")
    image.thumbnail((360,280),Image.Resampling.LANCZOS)
    if image.getextrema()[3][0]==255:
        w,h=image.size
        px=image.load()
        edge={(x,0) for x in range(w)}|{(x,h-1) for x in range(w)}|{(0,y) for y in range(h)}|{(w-1,y) for y in range(h)}
        background,n=Counter(px[p][:3] for p in edge).most_common(1)[0]
        if n>=len(edge)*0.68:
            pending=deque(edge);seen=set()
            while pending:
                p=pending.popleft()
                if p in seen:
                    continue
                seen.add(p)
                x,y=p
                if max(abs(a-b) for a,b in zip(px[p][:3],background))<=15:
                    px[p]=(*px[p][:3],0)
                    pending.extend((u,v) for u,v in ((x-1,y),(x+1,y),(x,y-1),(x,y+1)) if 0<=u<w and 0<=v<h)
    if image.getextrema()[3][0]==255:
        # Give a boxed official mark a transparent margin when its artwork has no removable solid edge.
        framed=Image.new("RGBA",(image.width+12,image.height+12))
        framed.paste(image,(6,6))
        image=framed
    bounds=image.getbbox()
    if bounds is None:
        raise ValueError("Empty mark")
    if image.getextrema()[3][0]==0 and bounds!=(0,0,image.width,image.height):
        icon=image.crop(bounds)
        image=Image.new("RGBA",(icon.width+8,icon.height+8))
        image.paste(icon,(4,4))
    output=BytesIO()
    image.save(output,"PNG",optimize=True)
    return ".png",output.getvalue()

def write_mark(name,data,info):
    ext,clean=normalise(data)
    filename="mark-"+key(name)+ext
    (ASSETS/filename).write_bytes(clean)
    return {"file":filename,**info}

def monochrome_asset(data):
    # The official press image places the white H inside a black panel above a caption.
    image=Image.open(BytesIO(data)).convert("L")
    dark=image.point(lambda p: 1 if p<48 else 0)
    def panel_edges(rows):
        mask=rows.tobytes()
        occupied=[row for row in range(rows.height)
                  if mask[row*rows.width:(row+1)*rows.width].count(1)>rows.width*.42]
        if not occupied:
            raise ValueError("The official logo panel could not be located")
        return occupied[0],occupied[-1]+1
    top,bottom=panel_edges(dark)
    left,right=panel_edges(dark.crop((0,top,dark.width,bottom)).transpose(Image.Transpose.TRANSPOSE))
    mark_pixels=image.crop((left+2,top+2,right-2,bottom-2))
    alpha=mark_pixels.point(lambda p: 0 if p<18 else 255 if p>232 else round((p-18)*255/214))
    mark=Image.new("RGBA",alpha.size)
    mark.putalpha(alpha)
    output=BytesIO();mark.save(output,"PNG");return output.getvalue()

def lexus_inline_asset(data):
    html=data.decode("utf-8")
    match=re.search(r'<svg\b(?=[^>]*\bdata-testid="logo")(?=[^>]*\baria-label="Lexus")[^>]*>.*?</svg>',html,re.DOTALL)
    if not match:
        raise ValueError("Expected the official Lexus inline signature")
    return match.group().encode("utf-8")

def refresh(name, old, entries):
    previous=old.get(name)
    curated=CURATED.get(key(name))
    if curated:
        url,page,transform=curated
        if previous and previous.get("source")==url and previous.get("variant")==transform and (ASSETS/previous["file"]).is_file():
            return previous
        try:
            data=fetch(url)
            if transform=="monochrome":
                data=monochrome_asset(data)
            elif transform=="inline logo":
                data=lexus_inline_asset(data)
            return write_mark(name,data,{"source":url,"page":page,"kind":"verified brand asset","variant":transform})
        except (OSError,ValueError,ElementTree.ParseError):
            return None if key(name)=="evgenesis" else previous
    if previous and previous.get("kind") in ("verified brand asset","brand reference"):
        return previous
    official=SITES.get(name)
    if official and (name in MODERN or not previous):
        for url,kind in official_assets(official,name in MODERN):
            try:
                return write_mark(name,fetch(url),{"source":url,"page":official,"kind":kind})
            except Exception:
                continue
    if not previous:
        entry=entries.get(ALIASES.get(key(name),key(name)))
        if entry:
            url=CATALOGUE+"/thumb/"+entry["slug"]+".png"
            try:
                return write_mark(name,fetch(url),{"source":entry["image"]["source"],"kind":"brand catalogue"})
            except Exception:
                pass
        if name in SIMPLE_MARKS:
            url=SIMPLE+SIMPLE_MARKS[name]+".svg"
            try:
                return write_mark(name,fetch(url),{"source":url,"kind":"brand vector"})
            except Exception:
                pass
    if previous and (ASSETS/previous["file"]).is_file():
        try:
            return write_mark(name,(ASSETS/previous["file"]).read_bytes(),{k:v for k,v in previous.items() if k!="file"})
        except Exception:
            return previous
    return None

def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("archive",type=Path)
    parser.add_argument("--reserve-and-curated",action="store_true")
    args=parser.parse_args()
    indexfile=ASSETS/"index.json"
    old=json.loads(indexfile.read_text(encoding="utf-8"))
    try:
        entries={key(s):row for row in json.loads(fetch(CATALOGUE+"/data.json")) for s in (row["name"],row["slug"])}
    except Exception:
        entries={}
    active=sorted((p.name for p in args.archive.iterdir() if p.is_dir()),key=str.casefold)
    active_keys={key(name) for name in active}
    queued=[name for name in active if not args.reserve_and_curated or key(name) in CURATED or not old.get(name)]
    known_keys={key(name) for name in old}
    reserves=[name for name in RESERVE_BRANDS if key(name) not in active_keys and key(name) not in known_keys]
    names=queued+reserves
    index=dict(old)
    with ThreadPoolExecutor(max_workers=12) as pool:
        for name,row in zip(names,pool.map(lambda n:refresh(n,old,entries),names)):
            if row or name in active:
                index[name]=row
    indexfile.write_text(json.dumps(index,ensure_ascii=False,separators=(",",":")),encoding="utf-8")
    print(f"Archive: {sum(bool(index.get(n)) for n in active)}/{len(active)} brand marks")
    print(f"Reserve: {sum(bool(row) and key(n) not in active_keys for n,row in index.items())} marks")

if __name__=="__main__":
    main()