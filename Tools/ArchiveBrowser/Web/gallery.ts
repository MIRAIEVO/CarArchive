type MediaRow={path:string;name:string;brand:string;model:string;kind:string;date:string;place:string;size:number};
type State={root:string;status:string;revision:number;limit:number;paired:string};
type Cover={path:string;stamp:string;count:number};
const mediaFields=["brandText","modelText","search","kind","after","before","place"] as const;
type MediaFilters=Partial<Record<typeof mediaFields[number],string>>;
type DirectorySearch={target:"brand"|"model";brand:string;model:string};
type LocationEntry={brand:string;model:string;media:boolean;offset:number;top:number;filters?:MediaFilters};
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
let directorySearch:DirectorySearch|undefined,mediaFilters:MediaFilters|undefined;
let items:MediaRow[]=[],selected=new Set<string>(),clip:{cmd:Command,paths:string[],root:string}|null=null, dragSource="";
const preferenceKey="cararchive-gallery-view";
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
function saveLocation(){history[historyIndex]={brand,model,media,offset,top:$("scroll").scrollTop,filters:mediaFilters};}
function openLocation(entry:LocationEntry){
 ({brand,model,media,offset,filters:mediaFilters}=entry);selected.clear();anchor=-1;active="";directorySearch=undefined;
 ($("folderSearch") as HTMLInputElement).value="";
 syncHistory();
 run(async()=>{await draw();if(history[historyIndex]===entry)$("scroll").scrollTop=entry.top;});
}
function navigate(b:string,m="",files=false,filters?:MediaFilters){
 const entry={brand:b,model:m,media:files,offset:0,top:0,filters};
 if(b===brand&&m===model&&files===media&&filters===mediaFilters){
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
function saveView(){try{localStorage.setItem(preferenceKey,JSON.stringify(view));}catch{} applyView();}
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
function cardText(name:string,detail:string){
 const text=el("div","","card-text");text.append(el("strong",name),el("small",detail));return text;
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
function drawDirectoryMatches(box:HTMLElement,filter:DirectorySearch){
 resetThumbs();
 box.className="directories"+(filter.target==="model"?" matches":"")+(view.groupByLetter?" grouped":"");
 const matches=(text:string,query:string)=>brandKey(query).split(/\s+/).every(word=>brandKey(text).includes(word));
 const entries=Object.entries(folders).filter(([name])=>matches(name,filter.brand))
  .flatMap(([name,models])=>filter.target==="brand"?[{brand:name,model:""}]:
    models.filter(model=>matches(model,filter.model)).map(model=>({brand:name,model})));
 const direction=view.sort==="name_desc"?-1:1;
 entries.sort((a,b)=>direction*collator.compare(a.model||a.brand,b.model||b.brand)||collator.compare(a.brand,b.brand));
 box.replaceChildren(directoryCards(entries,entry=>entry.model||entry.brand,entry=>{
  const name=entry.model||entry.brand,card=el("button","","card");
  card.title=entry.model?entry.brand+" / "+entry.model:name;
  card.onclick=()=>navigate(entry.brand,entry.model,!!entry.model);
  const art=el("div",entry.brand.slice(0,2).toUpperCase(),"art"),logo=logos.get(brandKey(entry.brand));
  if(logo)addMark(art,entry.brand,logo.file);
  card.append(art,cardText(name,entry.model?entry.brand:folders[entry.brand].length+" 个车型目录"));
  return card;
 }));
 $("stats").textContent=entries.length+(filter.target==="model"?" 个车型":" 个品牌");
 $("empty").hidden=entries.length>0;$("empty").textContent="没有匹配的目录。";buttons();
}
async function draw(){
 const rev=++version;
 $("heading").textContent=directorySearch?(directorySearch.target==="model"?"车型搜索结果":"品牌搜索结果"):
  mediaFilters?"媒体搜索结果":model||brand||(media?"全部媒体":"品牌");
 $("brandCrumb").hidden=!brand;$("brandCrumb").textContent=brand;$("modelCrumb").textContent=model;
 $("rename").hidden=!brand||!!directorySearch;$("pager").hidden=!media||!!directorySearch;
 const box=$("cards");
 if(directorySearch){drawDirectoryMatches(box,directorySearch);return;}
 const fragment=document.createDocumentFragment();
 const query=media?{brand,model,offset,...mediaFilters,sort:view.sort}:{brand};
 const [result,covers]=await Promise.all([
  state?.root?rpc("query",query):{total:0,bytes:0,videos:0,items:[]},
  state?.root&&brand&&!media?rpc("covers",{brand}):{} as Record<string,Cover>
 ]);if(rev!==version)return;
 total=result.total;items=media?result.items:[];if(media&&offset>0&&offset>=total){offset=Math.max(0,Math.floor((total-1)/120)*120);return draw();}
 resetThumbs();box.className=media?"media":"directories";
 box.classList.toggle("grouped",!media&&view.groupByLetter);
 if(media)items.forEach((r,i)=>{const card=el("button","","card");card.dataset.path=r.path;card.title=r.path+"\n"+(r.place||"地点未知");card.onclick=e=>selection(i,e);card.ondblclick=()=>run(()=>preview(r.path));
 const thumb=el("div",r.kind==="video"?"▷":"▧","photo");thumb.dataset.path=r.path;card.append(thumb,cardText(r.name,r.date+" · "+(r.place||r.model)));fragment.append(card);observer.observe(thumb);});
 else fragment.append(directoryCards(directoryNames(covers),name=>name,name=>{
 const card=el("button","","card");card.title=name;card.onclick=()=>brand?navigate(brand,name,true):navigate(name);
 if(brand){
  const dest=brand+"\\"+name;draggable(card,dest);drop(card,dest);card.oncontextmenu=e=>contextMenu(e,dest);
  const cover=covers[name];const thumb=el("div","\uE8B7","photo cover glyph");
  if(cover?.path){thumb.dataset.path=cover.path;observer.observe(thumb);}
  card.append(thumb,cardText(name,cover?cover.count+" 个文件":"空目录"));
 }
 else{const art=el("div",name.slice(0,2).toUpperCase(),"art");const logo=logos.get(brandKey(name));if(logo)addMark(art,name,logo.file);
 card.append(art,cardText(name,folders[name].length+" 个车型目录"));}
 return card; }));
 box.replaceChildren(fragment);$("empty").hidden=!!box.childElementCount;$("empty").textContent=!state?.root?"选择归档根目录，开始浏览。":media?"当前条件下没有媒体。":"尚无分类目录。";
 $("stats").textContent=(brand?"":Object.keys(folders).length+" 个品牌 · ")+(total-result.videos)+" 张照片 · "+result.videos+" 个视频 · "+bytes(result.bytes);
 $("page").textContent=(total?Math.floor(offset/120)+1:0)+" / "+Math.ceil(total/120);($("prev") as HTMLButtonElement).disabled=offset===0;($("next") as HTMLButtonElement).disabled=offset+120>=total;buttons();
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
let polling=false;async function tick(){if(polling)return;polling=true;try{state=await rpc("state");$("status").textContent=state.status;
 const k=state.root+"|"+state.revision+"|"+state.status;if(seen!==k){seen=k;await reload();}}finally{polling=false;}}
click("root",async()=>{if(await rpc("root")){history=[{brand:"",model:"",media:false,offset:0,top:0}];historyIndex=0;openLocation(history[0]);clip=null;seen="";await tick();}});click("settings",settings);
click("home",()=>navigate(""));click("brandCrumb",()=>navigate(brand));click("refresh",async()=>{await rpc("refresh");seen="";await tick();});
click("prev",()=>{offset=Math.max(0,offset-120);anchor=-1;return draw();});click("next",()=>{offset+=120;anchor=-1;return draw();});click("paste",paste);
click("rename",async()=>{const input=el("input") as HTMLInputElement;input.value=model||brand;const old=model?brand+"\\"+model:brand;
 if(await dialog("重命名目录",[input])&&input.value!==(model||brand))await change(async()=>{await rpc("rename",{path:old,name:input.value});if(model)model=input.value;else brand=input.value;});});
click("closePreview",()=>($("preview") as HTMLDialogElement).close());click("openFile",()=>rpc("open",{path:previewPath}));
document.querySelectorAll<HTMLElement>("[data-act]").forEach(n=>n.onclick=()=>run(()=>action(n.dataset.act as Command)));
function setDirectorySearch(filter:DirectorySearch|undefined){
 directorySearch=filter;
 selected.clear();anchor=-1;active="";
 $("scroll").scrollTop=0;run(draw);
}
$("folderSearch").oninput=()=>{
 const model=value("folderSearch").trim();
 setDirectorySearch(model?{target:"model",brand:"",model}:undefined);
};
const advance=$("advancedDialog") as HTMLDialogElement;
function syncSearchFields(){
 const target=value("searchTarget");
 $("modelField").hidden=target==="brand";
 $("scopeField").hidden=target!=="media";
 document.querySelectorAll<HTMLElement>(".media-field").forEach(field=>field.hidden=target!=="media");
}
$("searchTarget").onchange=syncSearchFields;
click("advancedSearch",()=>{
 const target=directorySearch?.target||"media";
 ($("searchTarget") as HTMLSelectElement).value=target;
 for(const field of mediaFields)($(field) as HTMLInputElement).value=mediaFilters?.[field]||"";
 if(directorySearch){
  ($("brandText") as HTMLInputElement).value=directorySearch.brand;
  ($("modelText") as HTMLInputElement).value=directorySearch.model;
 }
 ($("searchScope") as HTMLSelectElement).value=brand?"current":"all";
 syncSearchFields();
 advance.returnValue="cancel";advance.showModal();
});
advance.addEventListener("close",()=>{
 if(advance.returnValue==="cancel"||!advance.returnValue)return;
 const quick=$("folderSearch") as HTMLInputElement;
 if(advance.returnValue==="clear"){
  quick.value="";
  if(mediaFilters)navigate(brand,model,true);
  else setDirectorySearch(undefined);
  return;
 }
 const target=value("searchTarget") as "media"|"brand"|"model";
 const filters=Object.fromEntries(mediaFields.map(field=>[field,value(field).trim()]).filter(([,term])=>term)) as MediaFilters;
 if(target==="media"){
  const scoped=value("searchScope")==="current";
  navigate(scoped?brand:"",scoped?model:"",true,Object.keys(filters).length?filters:undefined);
 }else{
  quick.value=target==="model"?(filters.modelText||""):"";
  setDirectorySearch({target,brand:filters.brandText||"",model:quick.value});
 }
});
for(const ext of "jpg jpeg heic heif dng png webp mp4 mov m4v avi mkv wmv webm mts m2ts 3gp".split(" "))($("kind") as HTMLSelectElement).add(new Option(ext.toUpperCase(),"."+ext));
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
 const field=e.target as HTMLInputElement;if(field.name==="layout"||field.name==="size"){view[field.name]=field.value;saveView();}
 else if(field.id==="sort"){view.sort=field.value;offset=0;saveView();run(draw);}
};
document.addEventListener("pointerdown",e=>{
 const target=e.target as HTMLElement;
 if(!target.closest("#viewMenu,#view"))showView(false);
 if(!target.closest("#folderMenu"))$("folderMenu").hidden=true;
});
document.addEventListener("keydown",e=>{if(e.key==="Escape"){
 if(!$("viewMenu").hidden){showView(false);$("view").focus();}
 if(!$("folderMenu").hidden)$("folderMenu").hidden=true;
}});
run(async()=>{
 const marks:Record<string,{file:string}|null>=await fetch("logos/index.json").then(r=>r.ok?r.json():{}).catch(()=>({}));
 for(const [name,mark] of Object.entries(marks))if(mark)logos.set(brandKey(name),mark);
 await tick();setInterval(()=>{if(!document.hidden)run(tick);},1000);
});