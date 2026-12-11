type MediaRow={path:string;name:string;brand:string;model:string;kind:string;date:string;place:string;size:number};
type State={root:string;status:string;revision:number;limit:number;paired:string;view?:SavedView};
type SavedView={Layout:string;Size:string;Sort:string;GroupByLetter:boolean;CatalogColumn:CatalogColumn|"";CatalogDirection:1|-1};
type Cover={path:string;stamp:string;count:number};
type CatalogRow={Folder:string;Series:string;Code:string;Phase:string;Years:string;WorldwideLimit:string};
type CatalogSnapshot={revision:string;rows:CatalogRow[];folders?:string[];warning?:string};
type DirectorySearch={brand:string;model:string;withinBrand?:string;firstYear?:number;lastYear?:number;limited?:"yes"|"no";firstLimit?:number;lastLimit?:number};
type CatalogEntry={brand:string;name:string;row?:CatalogRow;cover?:Cover};
type ModelSearchReply={models:CatalogEntry[];unreadable:number};
type LocationEntry={brand:string;model:string;media:boolean;offset:number;top:number};
type Command="copy"|"move"|"label"|"transfer"|"recycle";
const $=(id:string)=>document.getElementById(id)!;
const value=(id:string)=>($(id) as HTMLInputElement).value;
const bridge=(window as any).chrome.webview;
const pending=new Map<number,{resolve:Function,reject:Function}>();let seq=0;
function rpc(cmd:string,args:object={}):Promise<any>{return new Promise((resolve,reject)=>{const id=++seq;pending.set(id,{resolve,reject});bridge.postMessage({v:1,id,cmd,args});});}
bridge.addEventListener("message",({data}:{data:any})=>{const p=pending.get(data.id);if(!p)return;pending.delete(data.id);data.error?p.reject(new Error(data.error)):p.resolve(data.result);});
const el=(tag:string,text="",cls="")=>{const n=document.createElement(tag);n.textContent=text;n.className=cls;return n;};
function click(id:string,work:()=>unknown){$(id).onclick=()=>run(work);}
function run(work:()=>unknown){Promise.resolve().then(work).catch(e=>{$("notice").textContent=e.message||String(e);});}
let folders:Record<string,string[]>={}, state:State;
const logos=new Map<string,{file:string}>();
const brandKey=(name:string)=>name.normalize("NFKD").replace(/\p{M}/gu,"").trim().replace(/[\s_-]+/g," ").toLowerCase();
let brand="",model="",media=false,offset=0,total=0,version=0,anchor=-1,active="",previewPath="",seen="",working=false;
let directorySearch:DirectorySearch|undefined;
let searchTimer:number|undefined, searchLoad:{key:string;task:Promise<ModelSearchReply>}|undefined;
const pageSize=120;
let items:MediaRow[]=[],selected=new Set<string>(),clip:{cmd:Command,paths:string[],root:string}|null=null, dragSource="";
const preferenceKey="cararchive-gallery-view";
let viewReady=false;
let view={layout:"grid",size:"medium",sort:"name",groupByLetter:false};
try{
 const saved=JSON.parse(localStorage.getItem(preferenceKey)||"null");
 if(saved){
  if(["grid","list"].includes(saved.layout))view.layout=saved.layout;
  if(["small","medium","large"].includes(saved.size))view.size=saved.size;
  if(["name","name_desc","recent","old","size"].includes(saved.sort))view.sort=saved.sort;
  view.groupByLetter=saved.groupByLetter===true;
 }
}catch{}
let history:LocationEntry[]=[{brand:"",model:"",media:false,offset:0,top:0}],historyIndex=0,folderTarget="";
let thumbEpoch=0,loading=0,queue:{path:string,node:HTMLElement,epoch:number}[]=[];
const observer=new IntersectionObserver(entries=>{for(const e of entries){if(e.isIntersecting){observer.unobserve(e.target);queue.push({path:(e.target as HTMLElement).dataset.path!,node:e.target as HTMLElement,epoch:thumbEpoch});}}pump();},{root:$("scroll"),rootMargin:"120px"});
function pump(){while(loading<4&&queue.length){const j=queue.shift()!;if(j.epoch!==thumbEpoch||!j.node.isConnected)continue;loading++;rpc("thumb",{path:j.path}).then(src=>{if(src&&j.node.isConnected&&j.epoch===thumbEpoch){const img=new Image();img.alt="";img.src=src;j.node.replaceChildren(img);}}).catch(()=>{}).finally(()=>{loading--;pump();});}}
function resetThumbs(){thumbEpoch++;observer.disconnect();queue=[];}
async function dialog(title:string,body:Node[],ok="确定"):Promise<boolean>{
 const d=$("modal") as HTMLDialogElement;if(d.open)return false;$("modalTitle").textContent=title;$("body").replaceChildren(...body);$("accept").textContent=ok;
 return new Promise(resolve=>{d.returnValue="cancel";d.addEventListener("close",()=>resolve(d.returnValue==="ok"),{once:true});d.showModal();});
}
const bytes=(n:number)=>n>=1073741824?(n/1073741824).toFixed(1)+" GB":(n/1048576).toFixed(1)+" MB";
function buttons(){const has=selected.size>0,show=media&&!directorySearch;$("selection-slot").hidden=!show;$("commands").hidden=!show||(!has&&!clip);$("count").textContent="已选 "+selected.size+" 项";
 document.querySelectorAll<HTMLButtonElement>("[data-act]").forEach(n=>n.disabled=!has||working);($("paste") as HTMLButtonElement).disabled=!clip||!model||working;
 document.querySelectorAll<HTMLElement>(".card[data-path]").forEach(n=>{const on=selected.has(n.dataset.path!);n.classList.toggle("selected",on);n.setAttribute("aria-pressed",String(on));});}
function syncHistory(){
 ($("back") as HTMLButtonElement).disabled=historyIndex===0;
 ($("forward") as HTMLButtonElement).disabled=historyIndex===history.length-1;
}
function saveLocation(){history[historyIndex]={brand,model,media,offset,top:$("scroll").scrollTop};}
function openLocation(entry:LocationEntry){
 if(brand!==entry.brand)catalogFilter=undefined;
 if(brand!==entry.brand || entry.media) catalogEditing=false;
 if(entry.brand&&!entry.model&&!entry.media) catalogMemory=undefined;
 clearTimeout(searchTimer);
 ({brand,model,media,offset}=entry);selected.clear();anchor=-1;active="";directorySearch=undefined;
 ($("folderSearch") as HTMLInputElement).value="";
 syncHistory();
 run(async()=>{await draw();if(history[historyIndex]===entry)$("scroll").scrollTop=entry.top;});
}
function navigate(b:string,m="",files=false){
 const entry={brand:b,model:m,media:files,offset:0,top:0};
 if(b===brand&&m===model&&files===media){
  if(directorySearch)openLocation(entry);return;
 }
 saveLocation();history.splice(historyIndex+1);
 history.push(entry);historyIndex=history.length-1;openLocation(entry);
}
function stepHistory(delta:number){const next=historyIndex+delta;if(next<0||next>=history.length)return;saveLocation();historyIndex=next;openLocation(history[next]);}
function applyView(){
 const box=$("cards");box.dataset.layout=view.layout;box.dataset.size=view.size;
 ($("sort") as HTMLSelectElement).value=view.sort;
 ($("groupByLetter") as HTMLInputElement).checked=view.groupByLetter;
 document.querySelectorAll<HTMLInputElement>("#viewMenu input[type=radio]").forEach(i=>i.checked=view[i.name as "layout"|"size"]===i.value);
}
function saveView(){
 applyView();
 if(!viewReady)return;
 const settings:SavedView={Layout:view.layout,Size:view.size,Sort:view.sort,GroupByLetter:view.groupByLetter,
  CatalogColumn:catalogSort?.column||"",CatalogDirection:catalogSort?.direction||1};
 run(()=>rpc("saveView",settings));
}
function restoreView(settings?:SavedView){
 if(viewReady)return;
 viewReady=true;
 if(settings){
  view={layout:settings.Layout,size:settings.Size,sort:settings.Sort,groupByLetter:settings.GroupByLetter};
  if(settings.CatalogColumn)catalogSort={column:settings.CatalogColumn,direction:settings.CatalogDirection};
  applyView();
 }else saveView();
}
const scroll=$("scroll");
new ResizeObserver(()=>{
 scroll.parentElement?.style.setProperty("--catalog-gutter",(scroll.offsetWidth-scroll.clientWidth)+"px");
 scheduleNameFit();
}).observe(scroll);

let nameFitFrame=0;
function scheduleNameFit(){
 cancelAnimationFrame(nameFitFrame);
 nameFitFrame=requestAnimationFrame(()=>{
  const names=[...$("cards").querySelectorAll<HTMLElement>(".fit-name")];
  for(const name of names) name.style.removeProperty("font-size");
  let long=names.filter(name=>name.getBoundingClientRect().height>2*parseFloat(getComputedStyle(name).lineHeight)+1);
  for(const size of [11,10,9,8]){
   for(const name of long) name.style.fontSize=size+"px";
   long=long.filter(name=>name.getBoundingClientRect().height>2*parseFloat(getComputedStyle(name).lineHeight)+1);
   if(!long.length)break;
  }
 });
}
function drop(target:HTMLElement,dest:string){target.ondragover=e=>{if(dragSource&&dragSource!==dest){e.preventDefault();target.classList.add("over");}};
 target.ondragleave=()=>target.classList.remove("over");target.ondrop=e=>{e.preventDefault();target.classList.remove("over");const src=dragSource;dragSource="";if(src&&src!==dest)run(()=>merge(src,dest));};}
function draggable(n:HTMLElement,src:string){n.draggable=true;n.ondragstart=e=>{dragSource=src;e.dataTransfer!.setData("text/plain",src);e.dataTransfer!.effectAllowed="move";};n.ondragend=()=>{dragSource="";document.querySelectorAll(".over").forEach(x=>x.classList.remove("over"));};}
function contextMenu(e:MouseEvent,source:string){
 e.preventDefault();folderTarget=source;const menu=$("folderMenu");menu.hidden=false;
 menu.style.left=Math.max(0,Math.min(e.clientX,innerWidth-menu.offsetWidth-8))+"px";
 menu.style.top=Math.max(0,Math.min(e.clientY,innerHeight-menu.offsetHeight-8))+"px";
 $("mergeDestination").focus();
}
const tonedMarks=new Map<string,string>();
function addMark(art:HTMLElement,name:string,file:string){
 const img=new Image();img.src="logos/"+encodeURIComponent(file);img.alt="";img.loading="lazy";
 img.onerror=()=>art.replaceChildren(document.createTextNode(name.slice(0,2).toUpperCase()));
 img.onload=()=>{
  if(!tonedMarks.has(file)){
   const canvas=document.createElement("canvas");canvas.width=canvas.height=24;
   const context=canvas.getContext("2d",{willReadFrequently:true});
   if(context){
    context.drawImage(img,0,0,24,24);
    const pixels=context.getImageData(0,0,24,24).data;
    let total=0,white=0,black=0;
    for(let i=0;i<pixels.length;i+=4){
     if(pixels[i+3]<140)continue;total++;
     if(Math.min(pixels[i],pixels[i+1],pixels[i+2])>224)white++;
     if(Math.max(pixels[i],pixels[i+1],pixels[i+2])<55)black++;
    }
    tonedMarks.set(file,total>0&&white/total>.88?"light":total>0&&black/total>.88?"dark":"color");
   }
  }
  img.dataset.tone=tonedMarks.get(file)||"color";
 };
 art.replaceChildren(img);
}
function cardText(name:string,detail:string,fitName=false){
 const text=el("div","","card-text");text.append(el("strong",name,fitName?"fit-name":""),el("small",detail));return text;
}
const collator=new Intl.Collator(undefined,{numeric:true,sensitivity:"base"});
function directoryBucket(name:string){
 const first=brandKey(name).charAt(0).toUpperCase();
 return /^[0-9A-Z]$/.test(first)?first:"#";
}
function jumpToGroup(letters:string[]){
 const dialog=$("jumpDialog") as HTMLDialogElement;
 const buttons=letters.map(letter=>{
  const button=el("button",letter);
  button.onclick=()=>{
   dialog.close();
   const target=document.getElementById("bucket-"+letter);
   target?.querySelector("button")?.focus({preventScroll:true});
   target?.scrollIntoView({block:"start"});
  };
  return button;
 });
 $("jumpLinks").replaceChildren(...buttons);
 dialog.showModal();
}
function directoryCards<T>(entries:T[], nameOf:(entry:T)=>string, makeCard:(entry:T)=>HTMLElement){
 const content=document.createDocumentFragment();
 if(!view.groupByLetter){for(const entry of entries)content.append(makeCard(entry));return content;}
 const groups=new Map<string,T[]>();
 for(const entry of entries){
  const letter=directoryBucket(nameOf(entry));
  const group=groups.get(letter);
  if(group)group.push(entry);else groups.set(letter,[entry]);
 }
 const letters=[...groups.keys()].sort((a,b)=>a==="#"?1:b==="#"?-1:a.localeCompare(b,"en"));
 for(const letter of letters){
  const group=el("div","","directory-group");group.id="bucket-"+letter;
  group.setAttribute("role","group");group.setAttribute("aria-label",letter);
  const header=el("h2","","directory-letter"),button=el("button",letter);
  button.setAttribute("aria-label",letter+" · 跳转分组");button.setAttribute("aria-haspopup","dialog");
  button.onclick=()=>jumpToGroup(letters);header.append(button);
  const grid=el("div","","directory-grid");
  for(const entry of groups.get(letter)!)grid.append(makeCard(entry));
  group.append(header,grid);content.append(group);
 }
 return content;
}
function directoryNames(cover:Record<string,Cover>){
 const names=brand?[...(folders[brand]||[])]:Object.keys(folders);
 const count=(n:string)=>brand?(cover[n]?.count||0):folders[n].length;
 return names.sort((a,b)=>{
  const name=collator.compare(a,b);
  if(view.sort==="size")return count(b)-count(a)||name;
  if(brand&&(view.sort==="recent"||view.sort==="old")){
   const first=cover[a]?.stamp||"", second=cover[b]?.stamp||"";
   if(!first||!second)return Number(!first)-Number(!second)||name;
   return (view.sort==="recent"?second.localeCompare(first):first.localeCompare(second))||name;
  }
  return view.sort==="name_desc"?-name:name;
 });
}
function selection(i:number,e:MouseEvent){if(working)return;const p=items[i].path;
 if(e.shiftKey&&anchor>=0){if(!e.ctrlKey)selected.clear();for(let j=Math.min(i,anchor);j<=Math.max(i,anchor);j++)selected.add(items[j].path);}
 else if(e.ctrlKey||e.metaKey){selected.has(p)?selected.delete(p):selected.add(p);anchor=i;}
 else{selected.clear();selected.add(p);anchor=i;}active=p;buttons();}
let scale=1,dx=0,dy=0,pan:{x:number,y:number}|null=null;
function position(){const area=$("zoomArea");dx=Math.min(0,Math.max(dx,area.clientWidth*(1-scale)));dy=Math.min(0,Math.max(dy,area.clientHeight*(1-scale)));$("big").style.transform="translate("+dx+"px,"+dy+"px) scale("+scale+")";}
function zoom(n:number,x?:number,y?:number){const area=$("zoomArea");x??=area.clientWidth/2;y??=area.clientHeight/2;const next=Math.max(1,Math.min(6,n));dx=x-(x-dx)*next/scale;dy=y-(y-dy)*next/scale;scale=next;position();}
$("zoomArea").onwheel=e=>{e.preventDefault();const r=$("zoomArea").getBoundingClientRect();zoom(scale*(e.deltaY<0?1.2:1/1.2),e.clientX-r.left,e.clientY-r.top);};
$("zoomArea").onpointerdown=e=>{pan={x:e.clientX,y:e.clientY};$("zoomArea").setPointerCapture(e.pointerId);};
$("zoomArea").onpointermove=e=>{if(pan){dx+=e.clientX-pan.x;dy+=e.clientY-pan.y;pan={x:e.clientX,y:e.clientY};position();}};
$("zoomArea").onlostpointercapture=()=>pan=null;
click("zoomFit",()=>zoom(1));click("zoomIn",()=>zoom(scale*1.4));click("zoomOut",()=>zoom(scale/1.4));
async function preview(p:string){previewPath=p;scale=1;dx=dy=0;position();const d=$("preview") as HTMLDialogElement;($("big") as HTMLImageElement).removeAttribute("src");$("caption").textContent=p.split("\\").pop()!;if(!d.open)d.showModal();
 const src=await rpc("thumb",{path:p,large:true});if(previewPath===p&&src)($("big") as HTMLImageElement).src=src;}
function yearRange(value:string){
 const match=value.normalize("NFKC").trim().match(/^(\d{4})\s*(?:([-–—~至])\s*(\d{4})?)?$/);
 if(!match)return undefined;
 const start=Number(match[1]);
 const last=match[3]?Number(match[3]):match[2]?Infinity:start;
 return last>=start?{start,last,rank:Number.isFinite(last)?(start+last)/2:start}:undefined;
}
function limitNumber(value:string){
 const match=value.normalize("NFKC").trim().match(/^((?:\d{1,3}(?:[ ,]\d{3})+|\d+))\s*(?:台|辆|units?)?$/i);
 const number=match?Number(match[1].replace(/[ ,]/g,"")):0;
 return Number.isSafeInteger(number)&&number>0?number:undefined;
}
function matchesDetails(entry:CatalogEntry,filter:DirectorySearch){
 const years=yearRange(entry.row?.Years||"");
 if((filter.firstYear!==undefined||filter.lastYear!==undefined)&&
    (!years||years.last<(filter.firstYear??-Infinity)||years.start>(filter.lastYear??Infinity)))return false;
 const limit=limitNumber(entry.row?.WorldwideLimit||"");
 if(filter.limited==="yes"&&limit===undefined||filter.limited==="no"&&limit!==undefined)return false;
 if(filter.firstLimit!==undefined||filter.lastLimit!==undefined)
  return limit!==undefined&&limit>=(filter.firstLimit??0)&&limit<=(filter.lastLimit??Infinity);
 return true;
}
function modelSearchResults(filter:DirectorySearch){
 const {brand,model,withinBrand}=filter;
 const key=JSON.stringify([state.root,state.revision,brand,model,withinBrand]);
 if(searchLoad?.key===key)return searchLoad.task;
 const task:Promise<ModelSearchReply>=rpc("modelSearch",{brand,model,withinBrand});
 searchLoad={key,task};
 void task.catch(()=>{if(searchLoad?.task===task)searchLoad=undefined;});
 return task;
}
function compareModels(a:CatalogEntry,b:CatalogEntry){
 const tie=collator.compare(a.name,b.name)||collator.compare(a.brand,b.brand);
 if(view.sort==="name_desc")return -tie;
 if(view.sort==="size")return (b.cover?.count||0)-(a.cover?.count||0)||tie;
 if(view.sort==="recent"||view.sort==="old"){
  const left=a.cover?.stamp||"",right=b.cover?.stamp||"";
  if(!left||!right)return Number(!left)-Number(!right)||tie;
  return (view.sort==="recent"?right.localeCompare(left):left.localeCompare(right))||tie;
 }
 return tie;
}
function modelTile(entry:CatalogEntry){
 const {brand,name,cover}=entry,card=el("button","","card");
 card.title=brand+" / "+name;card.onclick=()=>navigate(brand,name,true);
 const image=el("div","\uE8B7","photo cover glyph");
 if(cover?.path){image.dataset.path=cover.path;observer.observe(image);}
 card.append(image,cardText(name,brand,true));
 return card;
}
async function drawDirectoryMatches(box:HTMLElement,filter:DirectorySearch,revision:number){
 let result:ModelSearchReply;
 try{result=state.root?await modelSearchResults(filter):{models:[],unreadable:0};}
 catch(error){if(revision!==version)return;throw error;}
 if(revision!==version)return;
 const entries=result.models.filter(entry=>matchesDetails(entry,filter)).sort(compareModels);
 if(offset>=entries.length)offset=Math.max(0,Math.floor((entries.length-1)/pageSize)*pageSize);
 resetThumbs();
 if(view.layout==="list"){
  box.className="catalog matches";
  box.replaceChildren(catalogList(entries,true));
 }else{
  box.className="directories matches"+(view.groupByLetter?" grouped":"");
  box.replaceChildren(directoryCards(entries.slice(offset,offset+pageSize),entry=>entry.name,modelTile));
 }
 scheduleNameFit();
 $("stats").textContent=entries.length+" 个车型";
 $("notice").textContent=result.unreadable?result.unreadable+" 个品牌的工作簿暂不可读，相关字段可能缺失。":"";
 $("empty").hidden=entries.length>0;$("empty").textContent="没有匹配的车型。";
 updatePager(entries.length,entries.length>pageSize);buttons();
}

const catalogFields=[
 ["series","车系","Series"],["code","代号","Code"],["phase","中改","Phase"],
 ["years","年份","Years"],["worldwideLimit","全球限量","WorldwideLimit"]
] as const;
type CatalogField=typeof catalogFields[number];
type CatalogColumn=CatalogField[0]|"folder"|"count";
let catalogEditing=false,catalogSaving=0,catalogWrites=Promise.resolve();
type CatalogFacet={series:string;code?:string;phase?:string};
let catalogFilter:CatalogFacet|undefined;
const facetEntry=(row?:CatalogRow):Required<CatalogFacet>=>({
 series:row?.Series.trim()||"",code:row?.Code.trim()||"",phase:row?.Phase.trim()||""
});
const sameFacet=(a:string,b:string)=>a.toLocaleLowerCase()===b.toLocaleLowerCase();
function fitsFacet(row?:CatalogRow){
 if(!catalogFilter)return true;
 const candidate=facetEntry(row);
 return Object.entries(catalogFilter).every(([key,value])=>sameFacet(candidate[key as keyof CatalogFacet],value));
}
function renderCatalogFilter(count?:number){
 const visible=catalogLocation()&&view.layout==="list"&&!!catalogFilter;
 $("catalogFilter").hidden=!visible;
 if(!visible||count===undefined||!catalogFilter)return;
 const qualifiers=[catalogFilter.series||"车系未填写"];
 if(catalogFilter.code!==undefined)qualifiers.push(catalogFilter.code||"代号未填写");
 if(catalogFilter.phase!==undefined)qualifiers.push(catalogFilter.phase);
 $("catalogFilterTerms").textContent=qualifiers.join(" / ")+" · "+count+" 个车型";
}
function applyFacet(field:"series"|"code"|"phase",row:CatalogRow){
 const labels=facetEntry(row);
 catalogFilter={series:labels.series};
 if(field!=="series")catalogFilter.code=labels.code;
 if(field==="phase")catalogFilter.phase=labels.phase;
 $("scroll").scrollTop=0;
 run(async()=>{await draw();$("clearCatalogFilter").focus({preventScroll:true});});
}
function clearCatalogFilter(){
 catalogFilter=undefined;
 $("scroll").scrollTop=0;
 run(async()=>{await draw();$("folderSearch").focus({preventScroll:true});});
}
click("clearCatalogFilter",clearCatalogFilter);
let catalogSort:{column:CatalogColumn,direction:1|-1}|undefined;
let catalogMemory:{key:string,snapshot:CatalogSnapshot}|undefined;
const catalogDrafts=new Map<string,{previous:string;value:string;failed:boolean;pending:boolean}>();
let catalogOpen:{key:string,task:Promise<CatalogSnapshot>}|undefined;

function catalogLocation(){return !!state?.root&&!!brand&&!model&&!media&&!directorySearch;}
function catalogKey(){return JSON.stringify([state.root,brand]);}
function catalogLookup(name:string){return name.toLowerCase();}
function updateCatalogEdit(){
 const edit=$("catalogEdit") as HTMLButtonElement;
 edit.hidden=!catalogLocation();
 edit.disabled=catalogSaving>0;
 edit.setAttribute("aria-pressed",String(catalogEditing));
 $("catalogEditLabel").textContent=catalogEditing?"结束编辑":"编辑模式";
}
function readCatalog():Promise<CatalogSnapshot>{
 const key=catalogKey();
 if(catalogMemory?.key===key)return Promise.resolve(catalogMemory.snapshot);
 if(catalogOpen?.key===key)return catalogOpen.task;
 const task:Promise<CatalogSnapshot>=rpc("brandCatalog",{brand}).then(snapshot=>{
  if(catalogLocation()&&catalogKey()===key)catalogMemory={key,snapshot};
  return snapshot;
 }).finally(()=>{if(catalogOpen?.task===task)catalogOpen=undefined;});
 catalogOpen={key,task};
 return task;
}
function editableCell(rowName:string,field:CatalogField,value:string){
 const cell=el("td","","catalog-field");
 const [column,label]=field;
 const owner=brand,key=catalogKey(),draftKey=JSON.stringify([state.root,owner,rowName,column]);
 const button=el("button","","catalog-cell") as HTMLButtonElement;
 function showValue(){
  const draft=catalogDrafts.get(draftKey);
  button.textContent=draft?.value??value;
  button.classList.toggle("catalog-unsaved",!!draft?.failed);
  button.setAttribute("aria-label",rowName+" · "+label+(button.textContent?" · "+button.textContent:""));
  button.title=draft?.failed?"保存失败，点击重试":button.textContent||"填写"+label;
 }
 showValue();
 button.onclick=()=>{
  const prior=catalogDrafts.get(draftKey);
  if(prior?.pending)return;
  const input=el("input","","catalog-input") as HTMLInputElement;
  input.type="text";input.maxLength=32767;input.value=prior?.value??value;input.setAttribute("aria-label",rowName+" · "+label);
  if(prior?.failed)input.setAttribute("aria-invalid","true");
  let closed=false;
  function close(restoreFocus=false){
   if(closed)return;
   closed=true;
   input.replaceWith(button);
   showValue();
   if(restoreFocus)button.focus({preventScroll:true});
  }
  function save(restoreFocus=false){
   if(closed)return;
   const previous=prior?.previous??value;
   const entered=input.value;
   if(entered===previous){catalogDrafts.delete(draftKey);close(restoreFocus);return;}
   const draft={previous,value:entered,failed:false,pending:true};
   catalogDrafts.set(draftKey,draft);
   close(restoreFocus);
   catalogSaving++;
   updateCatalogEdit();
   catalogWrites=catalogWrites.then(async()=>{
    try{
     const snapshot:CatalogSnapshot=await rpc("editBrandCatalog",{brand:owner,folder:rowName,column,previous,value:entered});
     value=entered;
     if(catalogLocation()&&catalogKey()===key)catalogMemory={key,snapshot:{...snapshot,folders:folders[owner]}};
     catalogDrafts.delete(draftKey);
     $("notice").textContent="已保存到 Excel";
    }catch(error){
     draft.pending=false;draft.failed=true;
     $("notice").textContent=(error as Error).message+" 点击有边框的单元格重试。";
    }finally{catalogSaving--;showValue();updateCatalogEdit();}
   });
  }
  input.onkeydown=event=>{
   if(event.isComposing)return;
   if(event.key==="Enter"){event.preventDefault();save(true);}
   else if(event.key==="Escape"){
    event.preventDefault();catalogDrafts.delete(draftKey);close(true);
   }
  };
  input.onblur=()=>save();
  cell.replaceChildren(input);input.focus();input.select();
 };
 cell.append(button);
 return cell;
}
function catalogList(entries:CatalogEntry[],search=false){
 const table=el("table","","catalog-table") as HTMLTableElement;
 table.setAttribute("aria-label",search?"车型搜索结果":brand+"车型资料");
 const cells=catalogFields.map(([field,label])=>[field,label] as const);
 const columns:[CatalogColumn,string][]=[["folder","目录名称"],...cells,["count","文件数"]];
 const order=catalogSort;
 const header=table.createTHead().insertRow();
 for(const [column,label] of columns){
  const th=document.createElement("th");th.scope="col";th.dataset.column=column;
  const selected=order?.column===column;
  const direction=selected?order.direction:column==="folder"&&view.sort==="name_desc"?-1:1;
  const current=selected || !order && (column==="folder"&&view.sort.startsWith("name")||column==="count"&&view.sort==="size");
  th.setAttribute("aria-sort",current?(selected?direction===1:column!=="count"&&direction===1)?"ascending":"descending":"none");
  const button=el("button",label+(current?(th.getAttribute("aria-sort")==="ascending"?" ↑":" ↓"):""));
  button.onclick=()=>{
   catalogSort={column,direction:current?(th.getAttribute("aria-sort")==="ascending"?-1:1):1};
   saveView();offset=0;$("scroll").scrollTop=0;run(async()=>{await catalogWrites;await draw();});
  };
  th.append(button);header.append(th);
 }
 const models=search?[...entries]:entries.filter(entry=>fitsFacet(entry.row));
 if(!search)renderCatalogFilter(models.length);
 if(order)models.sort((a,b)=>{
  const names=collator.compare(a.name,b.name);
  const fallback=names||collator.compare(a.brand,b.brand);
  if(order.column==="folder")return order.direction*fallback;
  if(order.column==="count")return order.direction*((a.cover?.count||0)-(b.cover?.count||0))||fallback;
  const field=catalogFields.find(value=>value[0]===order.column)![2];
  const left=a.row?.[field]||"",right=b.row?.[field]||"";
  if(order.column==="years"||order.column==="worldwideLimit"){
   const number=order.column==="years"?(value:string)=>yearRange(value)?.rank:limitNumber;
   const l=number(left),r=number(right);
   if(l===undefined||r===undefined)return Number(l===undefined)-Number(r===undefined)||fallback;
   return order.direction*(l-r)||fallback;
  }
  if(!left||!right)return Number(!left)-Number(!right)||fallback;
  return order.direction*collator.compare(left,right)||fallback;
 });
 const group=view.groupByLetter&&(!order?view.sort.startsWith("name"):order.column==="folder");
 const buckets=new Map<string,CatalogEntry[]>();
 for(const entry of search?models.slice(offset,offset+pageSize):models){
  const letter=group?directoryBucket(entry.name):"";
  if(!buckets.has(letter))buckets.set(letter,[]);
  buckets.get(letter)!.push(entry);
 }
 const letters=[...buckets.keys()].filter(letter=>letter!=="#");
 if(buckets.has("#"))letters.push("#");
 const tbody=table.createTBody();
 let last="";
 for(const {name,brand:owner,cover,row:record} of letters.flatMap(letter=>buckets.get(letter)!)){
  const letter=group?directoryBucket(name):"";
  if(letter&&letter!==last){
   const bucket=tbody.insertRow();bucket.id="bucket-"+letter;bucket.className="catalog-bucket";
   const th=document.createElement("th");th.colSpan=columns.length;th.scope="rowgroup";
   const jump=el("button",letter);jump.title="跳转分组";jump.setAttribute("aria-haspopup","dialog");jump.onclick=()=>jumpToGroup(letters);
   th.append(jump);bucket.append(th);last=letter;
  }
  const row=tbody.insertRow();row.className="catalog-row";
  const button=el("button","","catalog-folder");button.title=name;button.onclick=()=>navigate(owner,name,true);
  const thumb=el("span","\uE8B7","photo cover glyph");
  if(cover?.path){thumb.dataset.path=cover.path;observer.observe(thumb);}
  const label=el("span","","catalog-label");label.append(el("strong",name,"fit-name"));
  if(search)label.append(el("small",owner));
  button.append(thumb,label);row.insertCell().append(button);
  for(const field of catalogFields){
   const value=record?.[field[2]]||"";
   if(catalogEditing&&!search)row.append(editableCell(name,field,value));
   else {
    const cell=row.insertCell();
    const key=field[0];
    if(record&&value.trim()&&(key==="series"||key==="code"||key==="phase")){
     const facet=el("button",value,"catalog-facet");
     const labels=facetEntry(record);
     const active=!!catalogFilter&&sameFacet(catalogFilter.series,labels.series)&&
      (key==="series" || catalogFilter.code!==undefined&&sameFacet(catalogFilter.code,labels.code))&&
      (key!=="phase" || catalogFilter.phase!==undefined&&sameFacet(catalogFilter.phase,labels.phase));
     facet.setAttribute("aria-label","筛选"+field[1]+" "+value);
     facet.setAttribute("aria-pressed",String(active));
     facet.title="筛选"+field[1]+" · "+value;
     facet.onclick=()=>{if(search)navigate(owner);applyFacet(key,record);};
     cell.append(facet);
    }else{cell.textContent=value;cell.title=value;}
   }
  }
  const count=row.insertCell();count.className="catalog-count";count.textContent=String(cover?.count||0);
  const dest=owner+"\\"+name;
  if(!catalogEditing||search)draggable(row,dest);
  drop(row,dest);row.oncontextmenu=e=>contextMenu(e,dest);
 }
 return table;
}

async function draw(){
 const rev=++version;
 updateCatalogEdit();renderCatalogFilter();
 ($("folderSearch") as HTMLInputElement).placeholder=brand?"搜索当前品牌车型":"搜索车型";
 $("heading").textContent=directorySearch?"车型搜索结果":model||brand||(media?"全部媒体":"品牌");
 $("brandCrumb").hidden=!brand;$("brandCrumb").textContent=brand;$("modelCrumb").textContent=model;
 ($("openFolder") as HTMLButtonElement).disabled=!state?.root;
 $("rename").hidden=!brand||!!directorySearch;$("pager").hidden=!media||!!directorySearch;
 const box=$("cards");
 if(directorySearch){await drawDirectoryMatches(box,directorySearch,rev);return;}
 const fragment=document.createDocumentFragment();
 const query=media?{brand,model,offset,sort:view.sort}:{brand};
 const [result,covers,catalog]=await Promise.all([
  state?.root?rpc("query",query):{total:0,bytes:0,videos:0,items:[]},
  state?.root&&brand&&!media?rpc("covers",{brand}):{} as Record<string,Cover>,
  catalogLocation()?readCatalog():undefined
 ]);if(rev!==version)return;
 if(catalog?.folders)folders[brand]=catalog.folders;
 total=result.total;items=media?result.items:[];if(media&&offset>0&&offset>=total){offset=Math.max(0,Math.floor((total-1)/120)*120);return draw();}
 resetThumbs();box.className=media?"media":"directories";
 box.classList.toggle("grouped",!media&&view.groupByLetter);
 if(media)items.forEach((r,i)=>{const card=el("button","","card");card.dataset.path=r.path;card.title=r.path+"\n"+(r.place||"地点未知");card.onclick=e=>selection(i,e);card.ondblclick=()=>run(()=>preview(r.path));
 const thumb=el("div",r.kind==="video"?"▷":"▧","photo");thumb.dataset.path=r.path;card.append(thumb,cardText(r.name,r.date+" · "+(r.place||r.model)));fragment.append(card);observer.observe(thumb);});
 else if(catalog&&view.layout==="list"){
  box.className="catalog";
  const records=new Map(catalog.rows.map(row=>[catalogLookup(row.Folder),row]));
  fragment.append(catalogList(directoryNames(covers).map(name=>({brand,name,row:records.get(catalogLookup(name)),cover:covers[name]}))));
 }
 else fragment.append(directoryCards(directoryNames(covers),name=>name,name=>{
 const card=el("button","","card");card.title=name;card.onclick=()=>brand?navigate(brand,name,true):navigate(name);
 if(brand){
  const dest=brand+"\\"+name;draggable(card,dest);drop(card,dest);card.oncontextmenu=e=>contextMenu(e,dest);
  const cover=covers[name];const thumb=el("div","\uE8B7","photo cover glyph");
  if(cover?.path){thumb.dataset.path=cover.path;observer.observe(thumb);}
  card.append(thumb,cardText(name,cover?cover.count+" 个文件":"空目录",true));
 }
 else{const art=el("div",name.slice(0,2).toUpperCase(),"art");const logo=logos.get(brandKey(name));if(logo)addMark(art,name,logo.file);
 card.append(art,cardText(name,folders[name].length+" 个车型目录",true));}
 return card; }));
 if(catalog?.warning)$("notice").textContent=catalog.warning;
 box.replaceChildren(fragment);scheduleNameFit();$("empty").hidden=!!box.childElementCount;$("empty").textContent=!state?.root?"选择归档根目录，开始浏览。":media?"当前条件下没有媒体。":"尚无分类目录。";
 $("stats").textContent=(brand?"":Object.keys(folders).length+" 个品牌 · ")+(total-result.videos)+" 张照片 · "+result.videos+" 个视频 · "+bytes(result.bytes);
 updatePager(total,media);buttons();
}
function updatePager(count:number,visible:boolean){
 $("pager").hidden=!visible;
 $("page").textContent=(count?Math.floor(offset/pageSize)+1:0)+" / "+Math.ceil(count/pageSize);
 ($("prev") as HTMLButtonElement).disabled=offset===0;
 ($("next") as HTMLButtonElement).disabled=offset+pageSize>=count;
}
async function reload(){folders=state.root?await rpc("folders"):{};await draw();}
async function change(work:()=>Promise<unknown>){if(working)return;working=true;buttons();$("notice").textContent="正在处理…";
 try{await work();selected.clear();$("notice").textContent="操作完成";seen="";await tick();}finally{working=false;buttons();}}
async function merge(src:string,dest:string){if(await dialog("合并车型目录",[el("p",src+" → "+dest),el("p","同名文件将追加序号。源目录清空后会移除。")],"合并"))await change(()=>rpc("merge",{source:src,dest}));}
async function chooseMerge(){
 $("folderMenu").hidden=true;const source=folderTarget;
 const search=el("input") as HTMLInputElement;search.type="search";search.placeholder="查找车型或品牌";
 const list=el("select") as HTMLSelectElement;list.size=9;list.setAttribute("aria-label","目标车型");
 const entries=Object.entries(folders).flatMap(([b,models])=>models.map(m=>({label:m+" / "+b,path:b+"\\"+m}))).filter(m=>m.path!==source);
 function filter(){
  const q=search.value.toLocaleLowerCase().trim().split(/\s+/);
  list.replaceChildren(...entries.filter(e=>q.every(t=>e.label.toLocaleLowerCase().includes(t))).slice(0,200).map(e=>new Option(e.label,e.path)));
  list.selectedIndex=0;($("accept") as HTMLButtonElement).disabled=list.options.length===0;
 }
 search.oninput=filter;
 const result=dialog("选择合并目标",[search,list],"继续");filter();
 const ok=await result;($("accept") as HTMLButtonElement).disabled=false;
 if(ok&&list.value)await merge(source,list.value);
}
async function action(cmd:Command){
 if(!selected.size||working)return;const paths=[...selected];
 if(cmd==="copy"||cmd==="move"){clip={cmd,paths,root:state.root};$("notice").textContent="已"+(cmd==="copy"?"复制":"剪切")+" "+paths.length+" 项，请打开目标车型并粘贴。";buttons();return;}
 let label="";
 if(cmd==="label"){const input=el("input") as HTMLInputElement;input.placeholder="国家或城市";if(!await dialog("标注 "+paths.length+" 项的地点",[input]))return;label=input.value;}
 else if(!await dialog(cmd==="transfer"?"创建再分类分组":"移入回收站",[el("p",cmd==="transfer"?"将所选 "+paths.length+" 个原文件移至分类器的受保护暂存目录，作为一组打开。":"将所选 "+paths.length+" 个文件放入 Windows 回收站。")]))return;
 await change(()=>rpc(cmd,{paths,label}));}
async function paste(){if(!clip||!model||working||clip.root!==state.root)return;const buffer=clip;const dest=brand+"\\"+model;
 if(await dialog(buffer.cmd==="move"?"移动到此车型":"复制到此车型",[el("p",buffer.paths.length+" 项 → "+dest)]))await change(async()=>{await rpc(buffer.cmd,{paths:buffer.paths,dest});clip=null;});}
async function settings(){
 const label=el("label","缩略图缓存上限（MiB）");const limit=el("input") as HTMLInputElement;limit.type="number";limit.min="64";limit.max="32768";limit.value=String(state.limit);
 const pair=el("button","选择配对的分类程序") as HTMLButtonElement;pair.type="button";pair.onclick=()=>run(async()=>{const v=await rpc("pair");if(v)pair.textContent=v;});
 const nodes:Node[]=[label,limit,el("small","达到上限后清理最早使用的缩略图至 80%。"),pair,el("small",state.paired||"尚未配对")];
 for(const j of state.root?await rpc("pending"):[]){const btn=el("button","继续 "+j.action+" · "+j.done+"/"+j.count) as HTMLButtonElement;btn.type="button";btn.onclick=()=>{($("modal") as HTMLDialogElement).close();run(()=>change(()=>rpc("resume",{id:j.id})));};nodes.push(btn);if(j.action==='transfer'){const undo=el('button','还原此次再分类交接') as HTMLButtonElement;undo.type='button';undo.onclick=()=>{($('modal') as HTMLDialogElement).close();run(async()=>{if(await dialog('还原到原目录',[el('p','保留源文件名，原位置存在冲突时停止。')]))await change(()=>rpc('rollback',{id:j.id}));});};nodes.push(undo);}}
 if(await dialog("图库设置",nodes))await rpc("limit",{value:Number(limit.value)});}
let polling=false;async function tick(){if(polling)return;polling=true;try{state=await rpc("state");restoreView(state.view);$("status").textContent=state.status;
 const k=state.root+"|"+state.revision+"|"+state.status;
 if(catalogSaving||document.querySelector(".catalog-input"))return;
 if(seen!==k){seen=k;await reload();}
 if(catalogLocation()&&catalogMemory?.key===catalogKey()&&!catalogOpen){
  const currentBrand=brand,cached=catalogMemory;
  const revision=await rpc("brandCatalogRevision",{brand:currentBrand});
  if(currentBrand===brand&&catalogMemory===cached&&revision!==cached.snapshot.revision){
   catalogMemory=undefined;await draw();
  }
 }
 }finally{polling=false;}}
window.addEventListener("focus",()=>{if(!catalogSaving&&!document.querySelector(".catalog-input")){catalogMemory=undefined;searchLoad=undefined;seen="";run(tick);}});
click("catalogEdit",async()=>{
 if(catalogSaving||!catalogLocation())return;
 catalogEditing=!catalogEditing;
 if(catalogEditing&&view.layout!=="list"){view.layout="list";saveView();}
 await draw();
});
click("root",async()=>{if(await rpc("root")){history=[{brand:"",model:"",media:false,offset:0,top:0}];historyIndex=0;openLocation(history[0]);clip=null;seen="";await tick();}});click("settings",settings);
click("home",()=>navigate(""));click("brandCrumb",()=>navigate(brand));click("refresh",async()=>{await rpc("refresh");catalogMemory=undefined;seen="";await tick();});
click("prev",()=>{offset=Math.max(0,offset-pageSize);anchor=-1;return draw();});click("next",()=>{offset+=pageSize;anchor=-1;return draw();});click("paste",paste);
click("openFolder",()=>rpc("openFolder",{brand,model}));
click("rename",async()=>{const input=el("input") as HTMLInputElement;input.value=model||brand;const old=model?brand+"\\"+model:brand;
 if(await dialog("重命名目录",[input])&&input.value!==(model||brand))await change(async()=>{await rpc("rename",{path:old,name:input.value});if(model)model=input.value;else brand=input.value;});});
click("closePreview",()=>($("preview") as HTMLDialogElement).close());click("openFile",()=>rpc("open",{path:previewPath}));
document.querySelectorAll<HTMLElement>("[data-act]").forEach(n=>n.onclick=()=>run(()=>action(n.dataset.act as Command)));
function setDirectorySearch(filter:DirectorySearch|undefined){
 clearTimeout(searchTimer);
 directorySearch=filter;offset=0;
 selected.clear();anchor=-1;active="";
 $("scroll").scrollTop=0;run(draw);
}
$("folderSearch").oninput=()=>{
 clearTimeout(searchTimer);
 version++;
 const term=value("folderSearch").trim();
 if(!term){setDirectorySearch(undefined);return;}
 searchTimer=window.setTimeout(()=>setDirectorySearch({brand:"",model:term,withinBrand:brand||undefined}),180);
};
const advance=$("advancedDialog") as HTMLDialogElement;
function configureLimitRange(){
 const disabled=value("limited")==="no";
 ($("limitRange") as HTMLFieldSetElement).disabled=disabled;
 if(disabled)for(const id of ["firstLimit","lastLimit"])($(id) as HTMLInputElement).value="";
}
$("limited").onchange=configureLimitRange;
click("advancedSearch",()=>{
 const previous=directorySearch;
 const defaults:Record<string,string|number|undefined>={
  brandText:previous?.brand||previous?.withinBrand,modelText:value("folderSearch"),
  firstYear:previous?.firstYear,lastYear:previous?.lastYear,limited:previous?.limited,
  firstLimit:previous?.firstLimit,lastLimit:previous?.lastLimit
 };
 for(const [id,initial] of Object.entries(defaults))($(id) as HTMLInputElement).value=initial===undefined?"":String(initial);
 configureLimitRange();
 advance.returnValue="cancel";advance.showModal();
});
advance.querySelector("form")!.addEventListener("submit",event=>{
 if((event.submitter as HTMLButtonElement)?.value!=="ok")return;
 for(const [min,max] of [["firstYear","lastYear"],["firstLimit","lastLimit"]]){
  const end=$(max) as HTMLInputElement;
  if(value(min)&&end.value&&Number(value(min))>Number(end.value)){
   event.preventDefault();
   end.setCustomValidity("结束值需大于或等于起始值。");
   end.reportValidity();end.setCustomValidity("");
   return;
  }
 }
});
advance.addEventListener("close",()=>{
 if(advance.returnValue==="cancel"||!advance.returnValue)return;
 const quick=$("folderSearch") as HTMLInputElement;
 if(advance.returnValue==="clear"){quick.value="";setDirectorySearch(undefined);return;}
 const number=(id:string)=>value(id)?Number(value(id)):undefined;
 quick.value=value("modelText").trim();
 setDirectorySearch({brand:value("brandText").trim(),model:quick.value,
  firstYear:number("firstYear"),lastYear:number("lastYear"),
  limited:value("limited") as DirectorySearch["limited"],
  firstLimit:number("firstLimit"),lastLimit:number("lastLimit")});
});
document.addEventListener("keydown",e=>{
 if(e.altKey&&(e.key==="ArrowLeft"||e.key==="ArrowRight")&&!document.querySelector("dialog[open]")){e.preventDefault();stepHistory(e.key==="ArrowLeft"?-1:1);return;}
 if(document.querySelector("dialog[open]")||!media||directorySearch||working||/INPUT|SELECT|TEXTAREA/.test((e.target as HTMLElement).tagName))return;
 const k=e.key.toLowerCase();if(e.ctrlKey&&k==="a"){selected=new Set(items.map(x=>x.path));buttons();}
 else if(e.ctrlKey&&k==="c")run(()=>action("copy"));else if(e.ctrlKey&&k==="x")run(()=>action("move"));else if(e.ctrlKey&&k==="v")run(paste);else if(k==="delete")run(()=>action("recycle"));else if((k==="enter"||k===" ")&&active)run(()=>preview(active));
 else if(k.startsWith("arrow")&&items.length){const cols=getComputedStyle($("cards")).gridTemplateColumns.split(" ").length;const delta:Record<string,number>={arrowleft:-1,arrowright:1,arrowup:-cols,arrowdown:cols};
 const i=Math.max(0,Math.min(items.length-1,items.findIndex(r=>r.path===active)+(delta[k]??0)));selection(i,e as unknown as MouseEvent);($("cards").children[i] as HTMLElement).focus();}else return;e.preventDefault();});
click("mergeDestination",chooseMerge);
click("back",()=>stepHistory(-1));click("forward",()=>stepHistory(1));syncHistory();applyView();
function showView(open:boolean){$("viewMenu").hidden=!open;$("view").setAttribute("aria-expanded",String(open));}
click("view",()=>showView($("viewMenu").hidden));
$("viewMenu").onchange=e=>{
 if(e.target===$("groupByLetter")){
  view.groupByLetter=(e.target as HTMLInputElement).checked;saveView();
  if(!media||directorySearch){$("scroll").scrollTop=0;run(draw);}return;
 }
 const field=e.target as HTMLInputElement;if(field.name==="layout"||field.name==="size"){view[field.name]=field.value;if(view.layout!=="list")catalogEditing=false;saveView();run(draw);}
 else if(field.id==="sort"){view.sort=field.value;catalogSort=undefined;offset=0;saveView();run(draw);}
};
document.addEventListener("pointerdown",e=>{
 const target=e.target as HTMLElement;
 if(!target.closest("#viewMenu,#view"))showView(false);
 if(!target.closest("#folderMenu"))$("folderMenu").hidden=true;
});
document.addEventListener("keydown",e=>{if(e.key==="Escape"){
 if(!$("viewMenu").hidden){showView(false);$("view").focus();}
 if(!$("folderMenu").hidden)$("folderMenu").hidden=true;
 if(!e.defaultPrevented&&catalogFilter&&!$("catalogFilter").hidden&&!document.querySelector("dialog[open],.catalog-input")&&
  !(e.target as HTMLElement).matches("input,textarea,select"))clearCatalogFilter();
}});
run(async()=>{
 const marks:Record<string,{file:string}|null>=await fetch("logos/index.json").then(r=>r.ok?r.json():{}).catch(()=>({}));
 for(const [name,mark] of Object.entries(marks))if(mark)logos.set(brandKey(name),mark);
 await tick();setInterval(()=>{if(!document.hidden)run(tick);},1000);
});