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
 findings:['Unmatched folders','Orphaned Workshop','Multiple installs'].map((category,i)=>({
 category,id:'finding'+i,source:'Steam',path:'C:\\Games\\'+['Legacy Mods','Workshop\\700124','Archive\\Echo Drift'][i],
 bytes:[9,7,12][i]*GB,partial:false,eligible:false
 }))}

type Node={id:string,name:string,alias:string,bytes:number,delta:number,folder:boolean,files:number,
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
export const root=folder('C:\\',[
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
export const files=[...nodes.values()].filter(n=>!n.folder).sort((a,b)=>b.bytes-a.bytes)
export const categories=codes.map(code=>({id:code,category:true,name:code,code,bytes:sum(files.filter(n=>n.code===code))}))
export const folders=root.children!
export function branch(id=root.id){
 const node=nodes.get(id)!
 const map=node.children??[]
 return {node,map,page:page(map)}
}
export const snapshot={errors:0,skipped:0,branch:branch(),categories,previous:ago(3),
 recent:[1,7,30].map(days=>page(files.filter(x=>x.date>=ago(days))))}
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
 const logicalDeltaBytes=grown.reduce((s,x)=>s+x.deltaBytes,0)
 return {status:'ready',mode,availableModes:['last','7d','30d'],rootPath:root.name,latestUtc:ago(0),baselineUtc:ago(days),
 latestTotalBytes:root.bytes,baselineTotalBytes:root.bytes-logicalDeltaBytes,logicalDeltaBytes,
 volumeFreeDeltaBytes:-logicalDeltaBytes,quarantineBytes:0,otherDeltaBytes:0,grown,newFolders:[],removedFolders:[]}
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
 return {id:'model'+i,name,platform,bytes,uniqueBytes:i===5?0:bytes,sharedBlobs:i>=4?1:0,
   blocked:i>=4,linked:false,kind:'model',format:i>=4?'Ollama':'GGUF',path:'C:\\Models\\'+(i>=4?'Ollama':name),
   lastUsed:ago(i*11+1),isDirectory:false,busy:false}
})
