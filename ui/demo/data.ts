export const GB=1e9
export const ago=(days:number)=>new Date(Date.now()-days*86400000).toISOString()
export const page=<T>(rows:T[])=>({total:rows.length,rows})
export const sum=(rows:{bytes:number}[])=>rows.reduce((n,x)=>n+x.bytes,0)
const codes=['video','images','audio','archives','installers','documents','code','other']
const gameNames=['Orbit Frontier','Ember Circuit','Sky Harbor','Neon Rally','Crystal Vale','Echo Drift']
export const games=gameNames.map((name,i)=>({
 name,id:'game'+i,path:'C:\\Games\\'+name,source:['Steam','Epic Games','Steam','GOG','Xbox','Steam'][i],
 bytes:[78,45,36,26,18,12][i]*GB,workshop:[19,0,8,0,0,1][i]*GB,
 shaders:[3,2,1,1,1,0][i]*GB,played:ago(i*i*6+.2),partial:false
}))
export const library={games,gpu:3*GB,skipped:0,folders:[],
 findings:['Unmatched folders','Orphaned Workshop','Multiple installs','Pending downloads'].map((category,i)=>({
 category,id:'finding'+i,source:'Steam',path:'C:\\Games\\'+['Legacy Mods','Workshop\\700124','Archive\\Echo Drift','Steam\\steamapps\\downloading\\700125'][i],
 bytes:[9,7,12,2][i]*GB,partial:false,eligible:i===3
 }))}

type Node={id:string,name:string,alias:string,bytes:number,delta:number,folder:boolean,files:number,directories?:number,
 storageFlags?:number,physical?:number,cloudBytes?:number,
 date:string,fresh:boolean,code:string,children?:Node[]}
const nodes=new Map<string,Node>()
function node(name:string,gb:number,code:string,age:number,children?:Node[]):Node{
 const id=String(nodes.size)
 const bytes=children?sum(children):gb*GB
 const delta=children?children.reduce((s,n)=>s+n.delta,0):age<3?bytes:0
 const item={id,name,alias:(children?'Folder ':'File ')+id,bytes,delta,code,folder:!!children,
   files:children?children.reduce((s,n)=>s+n.files,0):1,date:ago(age),fresh:age<7,children}
 nodes.set(id,item)
 return item
}
function folder(name:string,children:Node[]){
 return node(name,0,'other',Math.min(...children.map(c=>Date.now()-Date.parse(c.date)))/86400000,children)
}
const packs=(name:string,gb:number,age:number)=>folder(name,[
 node('textures.pak',gb*.5,'archives',age),node('world.pak',gb*.3,'archives',age+8),
 node('intro.mp4',gb*.15,'video',90),node('music.flac',gb*.05,'audio',90)])
const systemTree=folder('C:\\',[
 folder('Games',[...games.map((g,i)=>packs(g.name,g.bytes/GB,i?40+i:.2)),packs('Workshop',35,5),packs('Shaders',11,1)]),
 folder('Media',[folder('Captures',[node('Finals-4K.mov',47,'video',.1),node('Replay.mp4',29,'video',3),node('Recap.mov',16,'video',12)]),
 node('Panoramas.psb',23,'images',.5),node('Studio.wav',8,'audio',127)]),
 folder('Models',[node('Atlas-Q6.gguf',28,'other',.7),node('Atlas-copy.gguf',28,'other',23),
 node('Nebula.gguf',14,'other',45),node('Nebula-copy.gguf',14,'other',59),node('Ollama.blob',20,'other',8)]),
 folder('Projects',[packs('Terrain',38,2),node('build.cache',24,'code',.2),node('engine.lib',17,'code',52)]),
 folder('Downloads',[node('Recovery.iso',28,'installers',189),node('Demo.zip',13,'archives',1),node('Editor.msi',5,'installers',4)]),
 folder('Windows',[node('hiberfil.sys',12,'other',40),node('pagefile.sys',8,'other',12),packs('Components',24,82)]),
 folder('Backups',[node('Snapshot.tar',27,'archives',122),node('Project.zip',11,'archives',18)]),
 folder('Documents',[node('Catalog.pdf',2,'documents',.3),node('Maps.psd',6,'images',16)])
])
const trees=[systemTree,folder('D:\\',[
 packs('Racing League',146,1),packs('City Builder',92,90),
 folder('Weights',[node('Aurora.gguf',64,'other',2),node('Canvas.safetensors',18,'other',20)])
]),folder('E:\\',[
 folder('Archive',[node('Season.zip',90,'archives',70)]),
 folder('Footage',[node('Sunrise.mov',68,'video',1)]),
 folder('Images',[node('Rescue.iso',7,'installers',10)])
])]
export const drives=trees.map(({name,bytes:Used},i)=>{
 const Total=[768,1024,512][i]*GB
 return {Letter:name[0],Name:['System','Games & Models','Portable SSD'][i],Format:i===2?'exFAT':'NTFS',
   Total,Used,Free:Total-Used,Percent:Math.round(1000*Used/Total)/10,
   LastSnapshotUtc:i===0?ago(.2):i===1?ago(7):null,SnapshotCount:i===0?2:i===1?1:0}
})
function classify(n:Node){
 if(n.code==='video')return 'video'
 if(n.code==='archives')return 'archive'
 if(n.name.endsWith('.iso'))return 'image'
 return /\.(gguf|safetensors|blob)$/.test(n.name)?'model':'other'
}
function scan(tree:Node,removed:Set<string>){
 const trails=new Map<string,Node[]>()
 const files:(Node & {kind:string,locked:boolean})[]=[]
 function visit(n:Node,parents:Node[]):Node{
   const row={...n},trail=[...parents,row]
   trails.set(n.id,trail)
   if(n.children){
     row.children=n.children.filter(x=>!removed.has(x.id)).map(x=>visit(x,trail))
     row.bytes=sum(row.children)
     row.files=row.children.reduce((s,x)=>s+x.files,0)
     row.directories=row.children.reduce((s,x)=>s+(x.folder?1+(x.directories??0):0),0)
     row.delta=row.children.reduce((s,x)=>s+x.delta,0)
     row.storageFlags=row.children.reduce((flags,c)=>flags|(c.storageFlags??0),0)
     row.physical=row.children.reduce((s,c)=>s+(c.physical??c.bytes),0)
     row.cloudBytes=row.children.reduce((s,c)=>s+(c.cloudBytes??0),0)
   }else if(n.name==='Atlas-copy.gguf'||n.name==='Snapshot.tar'||n.name==='Panoramas.psb'){
     row.storageFlags=n.name==='Atlas-copy.gguf'?1:n.name==='Panoramas.psb'?2:4
     row.physical=row.storageFlags===4?Math.round(row.bytes*.48):0
     row.cloudBytes=row.storageFlags===2?row.bytes:0
     files.push({...row,kind:classify(n),locked:row.storageFlags===2})
   }else files.push({...row,kind:classify(n),locked:n.name.endsWith('.blob')||parents.some(x=>x.name==='Windows')})
   return row
 }
 const root=visit(tree,[])
 files.sort((a,b)=>b.bytes-a.bytes)
 const otherMap=new Map<string,{bytes:number,files:number}>()
 for(const f of files){
   if(f.code!=='other')continue
   const dot=f.name.lastIndexOf('.')
   const ext=dot>0&&dot<f.name.length-1?f.name.slice(dot).toLowerCase():''
   const cur=otherMap.get(ext)??{bytes:0,files:0}
   cur.bytes+=f.bytes;cur.files++
   otherMap.set(ext,cur)
 }
 const otherExtensions=[...otherMap].map(([ext,v])=>({ext,bytes:v.bytes,files:v.files})).sort((a,b)=>b.bytes-a.bytes).slice(0,12)
 const categories=codes.map(code=>{
   const matched=files.filter(n=>n.code===code)
   return {id:code,category:true,name:code,code,bytes:sum(matched),files:matched.length,extensions:code==='other'?otherExtensions:null}
 })
 function branch(id=root.id){
   const trail=trails.get(id)??[root],node=trail.at(-1)!,map=node.children??[]
   return {node,map,page:page(map),trail}
 }
 const snapshot={breakdown:{accessDenied:7,reparseSkipped:12,cloudOnly:root.name.startsWith('C')?1:0,cloudLogical:root.name.startsWith('C')?20*GB:0,cloudPhysical:0,sparseCompressed:0,sparseLogical:0,sparsePhysical:0},cloud:root.name.startsWith('C')?[{path:'C:\\Cloud\\Aurora.gguf',logical:20*GB,bytes:0}]:[],errors:7,skipped:12,branch:branch(),categories,directories:root.directories??0,previous:ago(3),largest:files.slice(0,100),
   recent:[1,7,30].map(days=>page(files.filter(x=>x.date>=ago(days))))}
 return {root,folders:root.children!,files,categories,branch,snapshot}
}
export let {root,folders,files,categories,branch,snapshot}=scan(systemTree,new Set())
export function selectDrive(letter:string,removed:Set<string>){
 const tree=trees.find(t=>t.name[0]===letter?.[0])??systemTree
 ;({root,folders,files,categories,branch,snapshot}=scan(tree,removed))
}
function capture(name:string,days=0){
 const entries=new Map(folders.map(n=>[n.name,n.bytes]))
 if(days>=1){
   const [first,second,third]=folders
   entries.set(first.name,Math.max(0,first.bytes-32*GB))
   entries.set(second.name,second.bytes+14*GB)
   entries.delete(third.name)
   entries.set('Old exports',9*GB)
 }
 return {id:String(++sequence),date:ago(days),name,path:root.name,entries,
   bytes:[...entries.values()].reduce((s,n)=>s+n,0)}
}
let sequence=0
const histories=new Map<string,ReturnType<typeof capture>[]>()
export function history(name?:string){
 if(!histories.has(root.name))histories.set(root.name,[capture('Today',.2),capture('Last week',7)])
 const shots=histories.get(root.name)!
 if(name!==undefined)shots.unshift(capture(name||'Snapshot '+(shots.length+1)))
 return shots.map(({entries,...meta})=>meta)
}
export function compare(a:string,b:string){
 const shots=histories.get(root.name)!
 const from=shots.find(x=>x.id===a)!,to=shots.find(x=>x.id===b)!
 const groups:{id?:string,path:string,alias:string,delta:number}[][]=[[],[],[],[]]
 for(const key of new Set([...from.entries.keys(),...to.entries.keys()])){
   const old=from.entries.get(key),now=to.entries.get(key),delta=(now??0)-(old??0)
   const item=folders.find(n=>n.name===key)
   if(delta)groups[old===undefined?2:now===undefined?3:delta>0?0:1].push({
     path:root.name+key,alias:item?.alias??'••••',id:item?.id,delta})
 }
 for(const rows of groups)rows.sort((x,y)=>Math.abs(y.delta)-Math.abs(x.delta))
 return {delta:to.bytes-from.bytes,groups}
}
export function changes(mode='last'){
 const days=mode==='7d'?7:mode==='30d'?30:3
 const grown=folders.map(n=>{
   function growth(row:Node):number{
     return row.children?row.children.reduce((s,x)=>s+growth(x),0):row.date>=ago(days)?row.bytes:0
   }
   const deltaBytes=growth(n)
   return {name:n.name,path:root.name+n.name,alias:n.alias,kind:'folder',destination:'disk',
    currentBytes:n.bytes,previousBytes:n.bytes-deltaBytes,deltaBytes,nodeId:n.id,trail:[root,n]}
 }).filter(n=>n.deltaBytes).sort((a,b)=>b.deltaBytes-a.deltaBytes)
 const newlyObserved=grown.length>1?grown.pop():undefined
 const newFolders=newlyObserved?[{...newlyObserved,kind:'new',previousBytes:0,deltaBytes:newlyObserved.currentBytes}]:[]
 const removedFolders=[{kind:'removed',name:'Archive 2024',path:root.name+'Archive 2024',
  alias:'Folder 42',previousBytes:2*GB,currentBytes:0,deltaBytes:-2*GB,destination:'disk'}]
 const otherDeltaBytes=(newlyObserved?.deltaBytes??0)-2*GB
 const logicalDeltaBytes=grown.reduce((s,x)=>s+x.deltaBytes,0)+otherDeltaBytes
 return {status:'ready',mode,availableModes:['last','7d','30d'],rootPath:root.name,latestUtc:ago(0),baselineUtc:ago(days),
 latestTotalBytes:root.bytes,baselineTotalBytes:root.bytes-logicalDeltaBytes,logicalDeltaBytes,
 volumeFreeDeltaBytes:-logicalDeltaBytes,quarantineBytes:0,otherDeltaBytes,grown,shrunk:[],newFolders,removedFolders}
}

export const system={
 storage:[
 ['hiberfil.sys','Sleep image',12],['pagefile.sys','Paging space',8],['Windows.old','Rollback files',17],
 ['Delivery Optimization','Update cache',3],['WinSxS','Shared components',null],
 ['System Restore','Shadow copies',21],['Recycle Bin','Deleted files',6]
 ].map(([label,hint,n])=>({label,hint,status:n===null?'Requires administrator':'Measured',bytes:n===null?null:Number(n)*GB,drive:'C:'})),
 readiness:['Game Mode','Hardware-accelerated GPU scheduling','Power plan','Memory integrity','Startup'].map((label,i)=>({
 label,key:String(i),status:i===2?'Balanced':'Enabled',count:i===4?8:null}))
}

export const models=['Atlas-Q6.gguf','Atlas-copy.gguf','Nebula.gguf','Nebula-copy.gguf','Orbit:latest','Orbit:stable'].map((name,i)=>{
 const bytes=[28,28,14,14,20,20][i]*GB
 const platform=['LM Studio','Hugging Face','Hugging Face','LM Studio','Ollama','Ollama'][i]
 const gguf=i<2?{arch:'qwen2',quant:'Q6_K',paramsLabel:'32B',ctx:32768,layers:64,kvPer1k:268435456}
  :i<4?{arch:'llama',quant:'Q4_K_M',paramsLabel:'24B',ctx:16384,layers:48,kvPer1k:201326592}
  :{arch:'llama',quant:'Q4_K_M',paramsLabel:'32B',ctx:32768,layers:64,kvPer1k:268435456}
 return {cloudOnly:false,logicalBytes:bytes,id:'model'+i,name,platform,bytes,uniqueBytes:i>=4?0:bytes,
   exclusiveBytes:i>=4?0:bytes,otherModelRefs:i>=4?1:0,relation:i>=4?'shared-blob':'independent-copy',
   sharedBlobs:i>=4?1:0,blocked:false,canQuarantine:true,canDelete:true,directOnly:false,blockReason:null as string|null,linked:false,kind:'model',format:i>=4?'Ollama':'GGUF',path:'C:\\Models\\'+(i>=4?'Ollama':name),
   lastUsed:ago(i*11+1),isDirectory:false,busy:false,gguf:gguf as {arch:string,quant:string,paramsLabel:string,ctx:number,layers:number,kvPer1k:number}|null}
})

for(const [i,part] of ['checkpoints','loras','vae','controlnet','TorchHub'].entries()){
 const platform=i===4?'TorchHub':'ComfyUI'
 const name=['Canvas.safetensors','Ink-LoRA.safetensors','Studio-VAE.safetensors','Edge-ControlNet.safetensors','vision.bin'][i]
 const bytes=[8,0.6,0.4,2,3][i]*GB
 const base=i===4?'C:\\.cache\\torch\\hub\\':'C:\\ComfyUI\\models\\'+part+'\\'
 models.push({...models[0],id:'extra'+i,name,platform,path:base+name,bytes,uniqueBytes:bytes,
   exclusiveBytes:i===4?0:bytes,otherModelRefs:0,relation:i===4?'hardlink':'unique',
   linked:i===4,blocked:false,canQuarantine:true,canDelete:true,directOnly:false,blockReason:null,format:i===4?'BIN':'SafeTensors',gguf:null})
}
models.push({...models[0],id:'atlas-q4',name:'Atlas-Q4_K_M.gguf',path:'C:\\Models\\Atlas-Q4_K_M.gguf',
 bytes:19*GB,logicalBytes:19*GB,exclusiveBytes:19*GB,uniqueBytes:19*GB,relation:'unique',gguf:{...models[0].gguf!,quant:'Q4_K_M'}})
models.push({...models[0],id:'cloud',name:'Aurora.gguf',path:'C:\\Cloud\\Aurora.gguf',
 platform:'Local',cloudOnly:true,blocked:true,canQuarantine:false,canDelete:false,directOnly:false,blockReason:'cloud',logicalBytes:20*GB,bytes:0,uniqueBytes:0,
 exclusiveBytes:0,otherModelRefs:0,relation:'unique'})

export const devCaches=['uv','pip','Cargo','NuGet','npm','pnpm'].map((name,i)=>({
 id:'cache-'+i,category:'developer',name,platform:name,bytes:[7,3,4,8,2,6][i]*GB,
 path:'C:\\Sandbox\\'+['uv\\cache','pip\\cache','.cargo\\registry\\cache','.nuget\\packages','npm-cache','pnpm\\store'][i],
 files:1824+i*529,readOnly:false,canQuarantine:true,reasonCode:'cache',commands:[],samples:[]
}))
devCaches.push(
 {
  id:'cache-ruff',category:'developer',name:'Ruff',platform:'Ruff',bytes:1.8*GB,
  path:'C:\\Sandbox\\ruff\\cache',files:4120,readOnly:false,canQuarantine:true,reasonCode:'cache',commands:[],samples:[]
 },
 {
  id:'cache-windsurf',category:'developer',name:'Windsurf',platform:'Windsurf',bytes:2.4*GB,
  path:'C:\\Sandbox\\Windsurf\\CachedData',files:894,readOnly:false,canQuarantine:true,reasonCode:'cache',commands:[],samples:[]
 },
 {
  id:'cache-optix',category:'shader',name:'NVIDIA OptixCache',platform:'NVIDIA',bytes:3.1*GB,
  path:'C:\\Sandbox\\NVIDIA\\OptixCache',files:276,readOnly:false,canQuarantine:true,reasonCode:'shader-recompile',commands:[],samples:[]
 },
 {
  id:'cache-overlap-parent',category:'developer',name:'Custom cache directory',platform:'sccache',bytes:3*GB,
  path:'C:\\Sandbox\\BuildCaches',files:96,readOnly:true,canQuarantine:false,reasonCode:'overlapping-cache',commands:[],samples:[]
 },
 {
  id:'cache-overlap-child',category:'developer',name:'Nested build cache',platform:'Deno',bytes:2*GB,
  path:'C:\\Sandbox\\BuildCaches\\Deno',files:64,readOnly:true,canQuarantine:false,reasonCode:'overlapping-cache',commands:[],samples:[]
 },
 {
  id:'cache-hf',category:'developer',name:'HuggingFace Hub (see AI Radar)',platform:'Hugging Face',bytes:42*GB,
  path:'C:\\Sandbox\\.cache\\huggingface\\hub',files:98,readOnly:true,canQuarantine:false,reasonCode:'ai-radar-ref',commands:[],samples:[]
 }
)
export const virtual=['WSL2','Docker Desktop'].map((platform,i)=>({
 id:'virtual-'+i,category:'vhdx',platform,name:'ext4.vhdx',label:i?'Docker Desktop':'Ubuntu Studio',
 path:i?'C:\\Docker\\wsl\\data\\ext4.vhdx':'C:\\Packages\\UbuntuStudio\\LocalState\\ext4.vhdx',
 bytes:(i?86:54)*GB,allocatedBytes:(i?59:36)*GB,availability:i?'busy':'available',
 files:1,readOnly:true,canQuarantine:false,reasonCode:'vhdx-growth',
 commands:[i?'docker system df':'wsl --shutdown'],samples:[]
}))
