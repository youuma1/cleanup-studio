import {simulate} from './tweaks'
export const demo=true
import {tweakIds} from '../labels'
import {GB,ago,page,sum,root,branch,snapshot,categories,files,folders,changes,system,models,library,drives,history,compare,selectDrive,devCaches,virtual} from './data'
const MB=GB/1024

export const events=new EventTarget()
type Dictionary=Record<string,string>
declare const __DEMO_CATALOG__:{en:Dictionary,metadata:Dictionary,translations:Record<string,(string|null)[]>}
const {en,metadata:languages,translations}=__DEMO_CATALOG__
function locale(code:string):Dictionary{
 if(!Object.hasOwn(translations,code))return en
 const values=translations[code]
 return Object.fromEntries(Object.entries(en).map(([key,text],i)=>[key,values[i]??text]))
}
let prefs={selections:[[],[],[],[]] as string[][],profile:0,dark:true,backdrop:false,brand:'Cleanup Studio',privacy:false,user:null,
 theme:'Dark',lang:'en',choice:'en',languages,dict:locale('en'),probe:false,accent:null,tweaks:tweakIds,version:'2.4.0'}
const disk={label:'C:',name:root.name,system:true,total:drives[0].Total,free:drives[0].Free}
let devDryRun=false
let autoUpdates=false
let lastUpdate:ReturnType<typeof demoCheck>|undefined
function demoCheck(){
 const hook=(globalThis as any).__updateMock??{}
 return {checkedAt:new Date().toISOString(),versionOnly:true,currentVersion:prefs.version,latestVersion:prefs.version,
  updateAvailable:false,releaseUrl:'',changelog:'',command:'',bytes:0,install:false,publishedAt:'',
  mode:'portable',scope:'user',arch:'x64',flavor:'Lite',file:'',needsAdmin:false,unavailable:'',...hook}
}
let generation=0
let demoPaused=false
let pauseWaiters:(()=>void)[]=[]
function emit(type:string,detail:unknown){events.dispatchEvent(new CustomEvent(type,{detail}))}
async function analyze(){
 const token=++generation
 const start=performance.now()
 for(;;){
   if(token!==generation)throw -32800
   const progress=Math.min(1,(performance.now()-start)/1500)
   emit('meter',{directories:Math.floor(3142*progress),item:prefs.privacy?'':root.name,files:Math.floor(183412*progress),bytes:root.bytes*progress,top:files.slice(0,3)})
   if(progress===1)break
   await new Promise(resolve=>setTimeout(resolve,120))
 }
 return snapshot
}

type Item={id:string,name:string,bytes:number}
const vault=new Map<string,Item & {count:number,files:number,old14:boolean,old30:boolean,date:string,kind:string,expired:boolean,grouped:boolean}>()
for(const days of [0,19,45]){
 const id='sample-'+days
 vault.set(id,{id,name:'Archive-'+days+'.zip',kind:days===19?'Duplicate':'Disk',date:ago(days),bytes:(days+1)*1048576,
  count:1,files:1,old14:days>14,old30:days>30,expired:days>30,grouped:false})
}
const removed=new Set<string>()
function available(item:Pick<Item,'id'>){return !removed.has(item.id)}
function move(items:Item[],ids:string[],kind:string){
 const selected=items.filter(x=>available(x)&&ids.includes(x.id))
 for(const {id,name,bytes} of selected){
   vault.set(id,{id,name,bytes,count:1,files:1,old14:false,old30:false,date:ago(0),kind,expired:false,grouped:false})
   removed.add(id)
 }
 return {bytes:sum(selected),quarantined:selected.length,skipped:0,seconds:.4,failed:0,delta:0}
}
// These are the two known content matches in the synthetic catalog.
// The Orbit manifests share one physical layer and are not independent copies.
const duplicatePairs=[['model0','model1'],['model2','model3']]
const orbitIds=['model4','model5']
const demoRelocations=[
 {id:'reloc0',name:'demo/phi-4-mini',platform:'HuggingFace',sourcePath:'C:\\Models\\Hugging Face\\models--demo--phi-4-mini',targetPath:'D:\\AI-Archive\\models--demo--phi-4-mini',files:4,bytes:7*GB,stage:'committed',utc:ago(2),intact:true}
]
function radar(){
 const active=models.filter(available)
 const pairs=duplicatePairs.filter(pair=>pair.every(id=>!removed.has(id)))
 const sharedIds=orbitIds.filter(id=>!removed.has(id))
 const rows=active.map(r=>{
   const duplicateGroup=pairs.find(pair=>pair.includes(r.id))?.[0]??null
   return {...r,componentFolder:r.platform==='ComfyUI'?r.path.split('\\').at(-2):undefined,hasMmproj:r.id==='model0',transferable:r.platform==='LM Studio'&&!r.cloudOnly,relocatable:r.platform==='Hugging Face'&&!r.cloudOnly,duplicateGroup,crossEcosystem:!!duplicateGroup}
 })
 const blobGraph=sharedIds.length?[{k:'b0',b:20*GB,saved:sharedIds.length>1?20*GB*(sharedIds.length-1):0,kind:'shared-blob',ext:0,m:sharedIds}]:[]
 const duplicateBytes=rows.reduce((total,row)=>total+(row.duplicateGroup===row.id?row.bytes:0),0)
 return {rows,blobGraph,blobSummary:{totalBlobs:rows.length+1,sharedBlobs:sharedIds.length>1?1:0,uniqueBlobs:rows.length,sharedPhysicalBytes:sharedIds.length>1?20*GB:0,logicalSharedBytes:sharedIds.length>1?20*GB*sharedIds.length:0,dedupSavedBytes:sharedIds.length>1?20*GB*(sharedIds.length-1):0},
   ollamaAudit:{rootPath:prefs.privacy?'••••':'C:\\Models\\Ollama',validManifests:2,corruptManifests:0,corruptNames:[],missingBlobRefs:0,referencedBlobs:4,orphanBlobs:1,orphanBytes:420*MB,partialBlobs:0,partialBytes:0,totalStoreBytes:28*GB},
   relocations:prefs.privacy?[]:demoRelocations.filter(available),scanId:'ai',activeProcesses:[],totalModels:rows.length,logicalBytes:sum(rows),
   totalBytes:rows.reduce((n,r)=>n+r.uniqueBytes,0)+(sharedIds.length?20*GB:0),
   sharedBytes:sharedIds.length>1?20*GB:0,duplicateBytes,
   duplicateGroupCount:pairs.length,crossEcosystemDuplicateGroups:pairs.length,skipped:0,errors:0,errorDetails:[],
   hardware:{ramBytes:64*GB,vramBytes:16*GB,gpuCount:1,gpuName:prefs.privacy?'':'Sample GPU 16 GB'},
   locations:['Ollama','LM Studio','Hugging Face','ComfyUI','TorchHub'].map((platform,index)=>({platform,index,source:'Default',status:'Found',path:prefs.privacy?'••••':'C:\\Models\\'+platform}))}
}
const caches=([
 ['browser-chrome','Browser cache · Chrome',1],
 ['user-temp-files','Temporary files',0],
 ['windows-thumbnails','Thumbnail cache',0],
 ['bin','Recycle Bin',5]
] as const).map(([id,name,group],i)=>({
 name:String(name),id:String(id),group,files:id==='bin'?[]:[String(name)],direct:id!=='user-temp-files',count:245*(i+1),enabled:true,selected:id!=='bin',status:'Ready',bytes:id==='bin'?GB/2:GB*(3-i)
}))
const downloads=['Setup.exe','Studio.msi','Tools.exe'].map((name,i)=>({name,match:['current','older',''][i],id:'download'+i,ext:name.slice(-4),
 category:'installer',ageDays:38+i,date:ago(38+i),bytes:(i+1)*GB}))
const projects=['node_modules','target','bin'].map((name,i)=>({name,id:'dev'+i,kind:name,path:'C:\\Build\\'+name,
 restore:['npm ci','cargo build','dotnet build'][i],bytes:(3+i)*GB,eligible:GB,days:50,partial:false}))
const copies=[
 {name:'C:\\Archive\\Replay.mp4',id:'dup0',bytes:4*GB,keep:true,blocked:false,lastWriteUtc:ago(14),hasDate:true,links:1,hardLinked:false,ext:'.mp4',dimensions:null},
 {name:'C:\\Backup\\Replay.mp4',id:'dup1',bytes:4*GB,keep:false,blocked:false,lastWriteUtc:ago(2),hasDate:true,links:1,hardLinked:false,ext:'.mp4',dimensions:null}
]
let timer:number
function simulated(message='Simulation only · No system access'){
 const out=document.querySelector('output')!
 out.textContent=message
 out.hidden=false
 clearTimeout(timer)
 timer=window.setTimeout(()=>out.hidden=true,2300)
 return true
}
export async function perform(action:string,ids:string[],keepers?:string[]){
 let delta=0
 if(action==='purge14'||action==='purge30')action='purge'
 if(action==='purge'){
  const token=generation,total=ids.length
  const results:{id:string,status:string,reason:string,entries:number}[]=[]
  let purged=0,entriesDeleted=0,locked=0,unverified=0,failed=0,notProcessed=0
  emit('vault.purge',{done:0,total,deleted:0,locked:0,unverified:0,failed:0})
  for(let i=0;i<ids.length;i++){
   const id=ids[i],row=vault.get(id)
   if(token!==generation){notProcessed++;results.push({id,status:'notProcessed',reason:'cancelled',entries:row?.count??1})}
   else if(!row){failed++;results.push({id,status:'failed',reason:'Missing from vault',entries:1})}
   else if(id.startsWith('locked-')||row.name.toLowerCase().includes('locked')){locked++;results.push({id,status:'locked',reason:'inUse',entries:row.count})}
   else if(id.startsWith('unverified-')){unverified++;results.push({id,status:'unverified',reason:'Unverified quarantine payload',entries:row.count})}
   else{delta+=row.bytes;purged++;entriesDeleted+=row.count;results.push({id,status:'deleted',reason:'',entries:row.count});vault.delete(id)}
   if(total>1&&(total<200||i%100===0))await new Promise(resolve=>setTimeout(resolve,5))
   emit('vault.purge',{done:i+1,total,deleted:purged,deletedBytes:delta,deletedFiles:entriesDeleted,locked,unverified,failed})
  }
  return {delta,deletedBytes:delta,deletedFiles:entriesDeleted,purged,entriesDeleted,locked,unverified,failed,notProcessed,results}
 }
 if(['restore','folder'].includes(action)){
   for(const id of ids){removed.delete(id);vault.delete(id)}
 }else if(['disk','copies','file'].includes(action))move([...copies,...files.filter(x=>!x.locked)],ids,action)
 else simulated()
 return {delta}
}

let plan:string[]=[],cleanupDirect=false,aiDirect=false,hubAction=''
const wingetUpdated=new Set<string>()
const reminders=new Set(['Writer','Viewer'])
const localIgnores=new Map<string,{version:string,name:string,manager:string,id:string}>()
const extraPackages=[
 ['npm','@example/agent','1.2.0','1.3.0'],['pnpm','biome','1.9.3','1.9.4'],['uv','ruff','0.12.1','0.12.2'],['pip','httpx','0.27.0','0.28.1'],
 ['Skills','ui-review','a146ffe','cf90a14'],['Cargo','ripgrep','14.0.0','14.1.0'],['VS Code','example.theme','3.1.0',''],['.NET','dotnet-format','5.1.0',''],['pipx','black','24.10.0','']
].map(([manager,name,installed,available])=>({id:manager+'|'+name,key:manager+'|'+name,manager,name,installed,available,source:manager,idText:name,pinned:false}))
const demoMissingSources=[
 {manager:'PowerShell',reason:'NoUserModules'},
 {manager:'VS Code Insiders',reason:'NotInstalled'},
 {manager:'Cursor',reason:'NotInstalled'},
 {manager:'VSCodium',reason:'NotInstalled'},
 {manager:'PowerShell 7',reason:'NotInstalled'},
 {manager:'Bun',reason:'NotInstalled'},
 {manager:'Composer',reason:'NoGlobalPackages'},
 {manager:'Chocolatey',reason:'NotInstalled'},
 {manager:'GitHub CLI',reason:'NoExtensions'},
 {manager:'Scoop',reason:'NotInstalled'}
]
const recentUpdates:Record<string,unknown>[]=[]
const wingetBase=[
 {id:'w0',name:'Studio Editor',key:'Northwind.StudioEditor',idText:'Northwind.StudioEditor',info:'4.2.1 → 4.3.0',installed:'4.2.1',available:'4.3.0',source:'winget',scope:'machine',mayNeedAdmin:true,running:false,pinned:false,on:false},
 {id:'w1',name:'Vector Tools',key:'Atelier.VectorTools',idText:'Atelier.VectorTools',info:'1.9.4 → 2.0.1',installed:'1.9.4',available:'2.0.1',source:'winget',scope:'user',mayNeedAdmin:false,running:false,pinned:false,on:false},
 {id:'w2',name:'Orbit Launcher',key:'Orbit.Launcher',idText:'Orbit.Launcher',info:'2.8.0 → 2.9.0',installed:'2.8.0',available:'2.9.0',source:'msstore',scope:'user',mayNeedAdmin:false,running:false,pinned:true,on:true}
]
if(location.hash==='#stress-updates'){
 for(let i=0;i<600;i++){
  const id='Fixture.'+String(i).padStart(3,'0')
  wingetBase.push({...wingetBase[0],id,key:id,idText:id,name:id,mayNeedAdmin:false})
 }
}
const systemSources=['Windows Update','Drivers','Defender','WSL','Runtimes']
const systemBase=[
 {id:'sys-wu-1',key:'sys|windows|demo-cumulative',name:'Cumulative Update for Windows 11 (KB5039999)',idText:'KB5039999',kb:'KB5039999',info:'Security and quality rollup for Windows 11. Requires a restart.',source:'Windows Update',manager:'Windows Update',installed:'',available:'',change:'system',system:true,kind:'windows',severity:'Important',sizeBytes:420*MB,requiresAdmin:true,rebootRequired:true,canInstall:true,readOnly:false,pinned:false},
 {id:'sys-wu-2',key:'sys|windows|demo-net',name:'Security Update for .NET Framework (KB5040001)',idText:'KB5040001',kb:'KB5040001',info:'Fixes a remote code execution issue in the .NET runtime.',source:'Windows Update',manager:'Windows Update',installed:'',available:'',change:'system',system:true,kind:'windows',severity:'Critical',sizeBytes:86*MB,requiresAdmin:true,rebootRequired:true,canInstall:true,readOnly:false,pinned:false},
 {id:'sys-driver-1',key:'sys|driver|demo-wifi',name:'Wi-Fi 7 Network Adapter Driver',idText:'',kb:'',info:'Network adapters · PCI\\VEN_8086&DEV_272B',source:'Drivers',manager:'Drivers',installed:'',available:'',change:'system',system:true,kind:'driver',severity:'',sizeBytes:38*MB,requiresAdmin:true,rebootRequired:false,canInstall:true,readOnly:false,pinned:false},
 {id:'sys-defender',key:'sys|defender|defender',name:'Microsoft Defender Antivirus',idText:'',kb:'',info:'',source:'Defender',manager:'Defender',installed:'1.425.88.0',available:'',change:'component',system:true,kind:'defender',severity:'',sizeBytes:0,requiresAdmin:true,rebootRequired:false,canInstall:true,readOnly:false,detailCode:'defenderReady',pinned:false},
 {id:'sys-wsl',key:'sys|wsl|wsl',name:'WSL 2',idText:'',kb:'',info:'',source:'WSL',manager:'WSL',installed:'2.7.11.0',available:'',change:'component',system:true,kind:'wsl',severity:'',sizeBytes:0,requiresAdmin:true,rebootRequired:false,canInstall:true,readOnly:false,detailCode:'wslReady',pinned:false},
 {id:'sys-webview2',key:'sys|runtime|webview2',name:'Microsoft Edge WebView2 Runtime',idText:'',kb:'',info:'',source:'Runtimes',manager:'Runtimes',installed:'159.0.4402.78',available:'',change:'component',system:true,kind:'runtime',severity:'',sizeBytes:0,requiresAdmin:false,rebootRequired:false,canInstall:false,readOnly:true,detailCode:'runtimeManaged',pinned:false},
 {id:'sys-dotnet',key:'sys|runtime|dotnet-desktop',name:'.NET Desktop Runtime',idText:'',kb:'',info:'',source:'Runtimes',manager:'Runtimes',installed:'11.0.1',available:'',change:'component',system:true,kind:'runtime',severity:'',sizeBytes:0,requiresAdmin:false,rebootRequired:false,canInstall:false,readOnly:true,detailCode:'runtimeManaged',pinned:false},
 {id:'sys-vcpp',key:'sys|runtime|vcpp',name:'Microsoft Visual C++ Redistributable',idText:'',kb:'',info:'',source:'Runtimes',manager:'Runtimes',installed:'14.52.37029.0',available:'',change:'component',system:true,kind:'runtime',severity:'',sizeBytes:0,requiresAdmin:false,rebootRequired:false,canInstall:false,readOnly:true,detailCode:'runtimeManaged',pinned:false}
]
const systemUpdated=new Set<string>()
function decorateDemoRow<T extends Record<string,any>>(row:T){
 const ig=localIgnores.get(row.key)
 const localPin=!!ig&&(!ig.version||ig.version===row.available)
 return {...row,pinned:!!row.pinned||localPin,localPin,ignoredVersion:localPin&&ig?.version?ig.version:null,on:!!row.pinned||localPin}
}
const undoEntries=[
 {id:'u-reg',name:'Example Editor',utc:ago(.2),kind:'reg'},
 {id:'u-history',name:'AI Radar · 2',utc:ago(.4),kind:'history'},
 {id:'u-vault',undoKey:'demo-vault-link',name:'Archive-19.zip',utc:ago(1),kind:'vault'},
 {id:'u-tweak',name:'Show file extensions',utc:ago(2),kind:'tweak'},
 {id:'u-start',name:'Orbit Launcher',utc:ago(3),kind:'startup',enabled:false}
]
const modelUndo=new Map<string,string[]>()
const auditEntries=[
 {id:'aud-old-check',utc:ago(200),kind:'update-check',count:1,bytes:0,status:'ok',reversible:false,detail:''},
 {id:'aud-purge',utc:ago(190),kind:'quarantine',count:1,bytes:4*GB,status:'ok',reversible:false,detail:'purge'},
 {id:'aud-app',utc:ago(.8),kind:'uninstall',count:1,bytes:2*GB,status:'ok',reversible:false,detail:'Sample app'},
 {id:'aud-1',undoKey:'demo-missing-link',utc:ago(1),kind:'ai',count:2,bytes:14*GB,status:'ok',reversible:true,detail:'2 duplicate models'},
 {id:'aud-2',undoKeys:['demo-vault-link','demo-missing-link'],utc:ago(4),kind:'cleanup',count:3,bytes:6*GB,status:'ok',reversible:true,detail:'3 categories'}
]
let auditSequence=auditEntries.length
function recordAudit(kind:string,count:number,bytes:number,reversible=true,detail='',undoKey?:string){
 if(bytes<=0&&count<=0)return
 const row={id:'aud-'+(++auditSequence),utc:ago(0),kind,count,bytes,status:'ok',reversible,detail}
 auditEntries.unshift(undoKey?{...row,undoKey}:row)
}
const leftoverEntries=[
 {id:'l0',name:'OldRenderSuite',kind:'folder',confidence:'high',info:'AppData\\Local\\OldRenderSuite',bytes:420*MB,files:84,days:19},
 {id:'l1',name:'LegacyAudioPack',kind:'folder',confidence:'medium',info:'AppData\\Roaming\\LegacyAudioPack',bytes:190*MB,files:37,days:41},
 {id:'l2',name:'Desktop\\OldTool.lnk',kind:'shortcut',confidence:'high',info:'→ C:\\Apps\\OldTool\\oldtool.exe',bytes:2048,files:1,days:120},
 {id:'l3',name:'HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\App Paths\\oldtool.exe',kind:'apppath',confidence:'high',info:'→ C:\\Apps\\OldTool\\oldtool.exe',bytes:0,files:1,days:0},
 {id:'l4',name:'HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\\OldToolSync',kind:'run',confidence:'high',info:'→ C:\\Apps\\OldTool\\sync.exe --tray',bytes:0,files:1,days:0}
]
const startupEntries=[
 {id:'s0',name:'SecurityHealth',publisher:'Microsoft Corporation',info:'HKLM Run · Microsoft Corporation · C:\\Windows\\System32\\SecurityHealthSystray.exe',source:'HklmRun',sig:'signed',impact:'low',canToggle:true,isMicrosoft:true,readOnly:false,on:true,admin:true,critical:true},
 {id:'s1',name:'Orbit Launcher',publisher:'Orbit Interactive',info:'HKCU Run · Orbit Interactive · C:\\Apps\\Orbit\\launcher.exe --tray',source:'HkcuRun',sig:'signed',impact:'high',canToggle:true,isMicrosoft:false,readOnly:false,on:true,admin:false,critical:false},
 {id:'s2',name:'Cloud Notes Sync',publisher:'Atelier Software',info:'HKCU Run · Atelier Software · C:\\Apps\\CloudNotes\\sync.exe',source:'HkcuRun',sig:'unsigned',impact:'',canToggle:true,isMicrosoft:false,readOnly:false,on:false,admin:false,critical:false},
 {id:'s3',name:'DailyWorkspaceBackup',publisher:'Local User',info:'ScheduledTask · \\DailyWorkspaceBackup · C:\\Tools\\backup.exe --logon',source:'ScheduledTask',sig:'unsigned',impact:'medium',canToggle:true,isMicrosoft:false,readOnly:false,on:true,admin:false,critical:false},
 {id:'s4',name:'LegacyUpdater',publisher:'',info:'ScheduledTask · \\LegacyUpdater · C:\\Tools\\updater.exe --logon',source:'ScheduledTask',sig:'unsigned',impact:'medium',canToggle:false,isMicrosoft:false,readOnly:true,on:true,admin:true,critical:false},
 {id:'s5',name:'uBlock Origin',publisher:'Firefox',info:'BrowserExtension · Firefox · demo.content-filter · v1.60',source:'BrowserExtension',sig:'unchecked',permTags:['all-sites'],permRisk:'high',canToggle:false,isMicrosoft:false,readOnly:true,on:true,admin:false,critical:false},
 {id:'s6',name:'JSON Formatter',publisher:'Edge',info:'BrowserExtension · Edge · demo.json-formatter · v0.7.1',source:'BrowserExtension',sig:'unchecked',permTags:['low'],permRisk:'low',canToggle:false,isMicrosoft:false,readOnly:true,on:true,admin:false,critical:false}
]
const demoBookmarks=[
 {id:'bm0',name:'Downloads',path:'C:\\Downloads'},
 {id:'bm1',name:'Projects',path:'C:\\Projects'}
]
const settings={hidePhotos:false,watch:'',last:null,ttl:30,threshold:10,accent:false,tray:false,profile:'Basic',
 time:'10:00',schedule:'Off',portable:true,recovery:false,rules:[]}
let lastDiff:ReturnType<typeof compare>|undefined
let vaultRows:Array<Item>=[]
const boots=[new Date(Date.now()-86400000).toISOString(),new Date().toISOString()]
let selfCache=true
let previewCount=0
let filters:{depth:number,id:string,name:string,mask:string,path:string,days:number,enabled:boolean}[]=[]
const tracked=new Map<string,{repo:string,installedTag?:string}>()
type Params={repo?:string,installedTag?:string,store?:string,date?:string,depth?:number,profiles?:string[],mask?:string,days?:number,enabled?:boolean,slot?:number,selection?:string[],offset?:number,confirmed?:boolean,direct?:boolean,dryRun?:boolean,save?:boolean,preview?:boolean,action?:string,planId?:string,markdown?:boolean,private?:boolean,name?:string,text?:string,a?:string,b?:string,drive?:string,ids?:string[],sources?:string[],id?:string,mode?:string,tab?:string,lang?:string,theme?:string,privacy?:boolean,profile?:number}
async function dispatch(method:string,p:Params){
 if(method.startsWith('tweaks.'))return simulate(method,p,prefs.privacy)
 switch(method){
 case 'init':return prefs
 case 'ready':
   emit('metrics',{cpu:16,ram:11*GB,total:32*GB,disks:[disk]})
   return
 case 'boot.pin':{
  const next=boots.map(d=>d===p.date?'!'+d:d.replace('!','')).sort()
  boots.splice(0,boots.length,...next);return next
 }
 case 'boot.save':boots.push(new Date().toISOString());if(boots.length>12)boots.splice(boots[0].startsWith('!')?1:0,1);return [...boots]
 case 'boot.list':return [...boots]
 case 'boot.timeline':return [...boots].sort((a,b)=>a.replace('!','').localeCompare(b.replace('!',''))).map((date,i)=>({date:date.replace('!',''),pinned:date.startsWith('!'),added:i?1:0,removed:0,changed:i?1:0}))
 case 'boot.exportCurrent':case 'boot.export':return true
 case 'hub.sendTo':return [{name:'Example Writer.lnk',signature:'Signed',publisher:'Example Software'}]
 case 'hub.shellNew.disable':return true
 case 'hub.due':return reminders.size
 case 'hub.shellNew':return [{extension:'.large',kind:'Data',canDisable:false,signature:null,publisher:null,reason:'Exceeds 4 KiB safety limit'},...['Command','Data','FileName'].map((kind,i)=>({extension:'.sample'+i,kind,canDisable:true,signature:i?null:'Signed',publisher:i?null:'Example Software'})),{extension:'.example',kind:'NullFile',canDisable:true,signature:null,publisher:null}]
 case 'boot.drift':return boots.some(d=>d.startsWith('!'))||location.search.includes('drift')
   ?{status:'ready',added:2,removed:0,changed:1}:{status:'missing',added:0,removed:0,changed:0}
 case 'boot.driftDiff':return [{name:'Example Sync',source:'HkcuRun',change:'Changed',before:false,after:true},
   {name:'Example Updater',source:'ScheduledTask',change:'New',before:null,after:true}]
 case 'boot.compare':{
  const before=boots.indexOf(p.a!)===0,after=boots.indexOf(p.b!)===0
  return before===after?[]:[{name:'Example Sync',source:'HkcuRun',change:'Changed',before,after},
   {name:'Example Updater',source:'ScheduledTask',change:before?'New':'Removed',before:before?null:true,after:after?null:true}]
 }
 case 'env.script':simulated(prefs.dict['Demo only. No file was saved.']);return false
 case 'env.check':{
  const ids=p.ids??[]
  return {checkedItems:ids.map(id=>({id,available:true,version:'0.88.0',publisher:'Verified Publisher'}))}
 }
 case 'env.install':{
  const ids=p.ids??[]
  const results=[]
  for(let i=0;i<ids.length;i++){
   if(demoPaused)await new Promise<void>(resolve=>pauseWaiters.push(resolve))
   emit('env.queue',{step:i+1,total:ids.length,id:ids[i],stage:'installing',percent:60})
   await new Promise(resolve=>setTimeout(resolve,40))
   results.push({id:ids[i],status:'Completed',reason:'ok',retryable:false})
  }
  return {total:ids.length,installed:results.length,failed:0,cancelled:0,results}
 }
 case 'env.export':simulated(prefs.dict['Demo only. No file was saved.']);return {items:[{id:'Git.Git',status:'Installed'}],profiles:p.profiles,sets:1,rules:filters.map(({mask,days})=>({mask,days})),pins:[],skips:[]}
 case 'env.preview':return {items:[{id:'Git.Git',status:'Installed'},{id:'Microsoft.PowerToys',status:'Missing locally'},{id:'Example.Editor',status:'Conflict',localPin:'1.9',profilePin:'2.0'}],differences:[{id:'Git.Git',before:'2.49',after:'2.50'},{id:'Example.NewTool',before:null,after:'1.0'}],profiles:['dev'],sets:1,rules:[{mask:'*.tmp',days:30}],pins:['Example.Editor 2.0'],skips:[]}
 case 'palette.index':return prefs.privacy?{rules:[],snapshots:[],models:[],backups:[]}:{rules:filters.map(f=>f.name),snapshots:[...boots],models:models.filter(available).map(m=>m.name),backups:['reg:sample01','HuggingFace · demo/phi-4-mini']}
 case 'disk.bookmarks':return prefs.privacy?[]:[...demoBookmarks]
 case 'disk.bookmarks.add':{
  if(!prefs.privacy&&demoBookmarks.length<16)demoBookmarks.push({id:'bm'+demoBookmarks.length,name:'Models',path:'C:\\Models'})
  return prefs.privacy?[]:[...demoBookmarks]
 }
 case 'disk.bookmarks.remove':{
  const idx=demoBookmarks.findIndex(x=>x.id===p.id)
  if(idx>=0)demoBookmarks.splice(idx,1)
  return prefs.privacy?[]:[...demoBookmarks]
 }
 case 'filters.move':return {moved:previewCount}
 case 'filters.preview':{
  const mask=filters.find(f=>f.id===p.id)?.mask??''
  function matches(name:string,glob:string){
   let positions=new Set([0])
   for(const c of glob.toLowerCase()){
    const next=new Set<number>()
    for(const i of positions){
     if(c==='*'){for(let j=i;j<=name.length;j++)next.add(j)}
     else if(i<name.length&&(c==='?'||c===name[i]))next.add(i+1)
    }
    positions=next
   }
   return positions.has(name.length)
  }
  const [include,...exclude]=mask.split(';')
  const candidates=['sample.tmp','keep.tmp','sample.log','keep.log'].filter(n=>matches(n,include))
  const excludedExamples=candidates.filter(n=>exclude.some(x=>matches(n,x.slice(1))))
  const examples=candidates.filter(n=>!excludedExamples.includes(n))
  previewCount=examples.length
  return {plan:'demo',limited:false,count:examples.length,bytes:4096*examples.length,skipped:0,examples,excludedExamples,excludedCount:excludedExamples.length}
 }
 case 'filters.list':return filters
 case 'filters.remove':return filters=filters.filter(f=>f.id!==p.id)
 case 'filters.save':return filters=[...filters.filter(f=>f.id!==p.id),{id:p.id||crypto.randomUUID(),path:'C:\\Sandbox',name:p.name!,mask:p.mask!,depth:p.depth??0,days:p.days!,enabled:p.enabled!}]
 case 'preferences':{
   if(p.selection&&p.slot!==undefined)prefs.selections[p.slot]=p.selection
   const choice=p.lang??prefs.choice
   const lang=choice in languages?choice:'en'
   const theme=p.theme??prefs.theme
   prefs={...prefs,choice,lang,dict:locale(lang),theme,dark:theme!=='Light',privacy:p.privacy??prefs.privacy,profile:p.profile??prefs.profile}
   document.documentElement.lang=lang
   return prefs
 }
 case 'cancel':demoPaused=false;pauseWaiters.splice(0).forEach(f=>f());generation++;return
 case 'queue.pause':demoPaused=true;return true
 case 'queue.resume':demoPaused=false;pauseWaiters.splice(0).forEach(f=>f());return true
 case 'disk.exportSlice':
   simulated(prefs.dict['Demo only. No file was saved.']);return false
 case 'disk.report':{
   const mask=prefs.privacy||p.private
   const row=(section:string,label:string,bytes:number,allocated?:number)=>({section,label:mask?'••••':label,bytes,allocated})
   const rows=[...drives.map(d=>row('Drive (used / total)',d.Letter+': '+d.Name,d.Used,d.Total)),
     {...row('X-Ray',root.name,root.bytes),breakdown:snapshot.breakdown}]
   if(lastDiff)rows.push(row('Snapshot Δ','',lastDiff.delta),...lastDiff.groups.flat().map(x=>row('Folder Δ',x.path,x.delta)))
   rows.push(...models.filter(available).map(x=>row('AI Radar',x.path,x.cloudOnly?x.logicalBytes:x.bytes,x.uniqueBytes)),
     ...devCaches.filter(available).map(x=>row('Dev',x.path,x.bytes)),
     ...virtual.map(x=>row('WSL / Docker',x.path,x.bytes,x.allocatedBytes)))
   const json=JSON.stringify(rows,null,2)
   await navigator.clipboard.writeText(p.markdown?'# Cleanup Studio (bytes)\n\n~~~json\n'+json+'\n~~~':json)
   return true
 }
 case 'disk.drives':return drives
 case 'disk.snapshots':return history()
 case 'disk.saveSnapshot':return history(p.name)
 case 'disk.diff':return lastDiff=compare(p.a!,p.b!)
 case 'disk.analyze':lastDiff=undefined;selectDrive(p.drive??'C',removed);return analyze()
 case 'disk.current':return snapshot
 case 'disk.getNode':return branch(p.id)
 case 'disk.getCategories':return page(categories)
 case 'disk.getLargest':return page(files.filter(x=>!p.id||x.code===p.id))
 case 'disk.getStale':return page(files.filter(x=>x.date<ago(60)))
 case 'disk.getGrowth':return page(folders.filter(x=>x.delta>0))
 case 'disk.changes':return {...changes(p.mode),quarantineCount:Array.from(vault.values()).reduce((n,x)=>n+x.count,0),quarantineBytes:sum(Array.from(vault.values()))}
 case 'disk.forecast':{
   const volume=drives.find(d=>d.Letter===root.name[0])!
   const disk={name:root.name,total:volume.Total,free:volume.Free}
   return {status:'declining',confidence:'high',drive:disk.name,sampleCount:14,spanDays:26,
   history:Array.from({length:14},(_,i)=>({day:new Date(Date.now()-(13-i)*2*86400000).toISOString().slice(0,10),free:disk.free+Math.round((13-i)*48*GB/7)})),
   currentFreeBytes:disk.free,totalBytes:disk.total,bytesPerWeek:-24*GB,daysUntilFull:Math.floor(disk.free*7/(24*GB)),driverName:folders[0].name}}
 case 'report':
 case 'preset.export':
 case 'trust.export':simulated(prefs.dict['Demo only. No file was saved.']);return false
 case 'trust.bundle':{
   if(p.preview)return {files:['summary.txt','sources.json','settings-redacted.json','recent-audit.json','system-health.json']}
   simulated(prefs.dict['Demo only. No file was saved.']);return false
 }
 case 'trust.diagnostics':{
   if(p.save){simulated(prefs.dict['Demo only. No file was saved.']);return false}
   const text=[
     `Cleanup Studio ${prefs.version} (Lite, Portable)`,
     'OS: Windows 10.0.26100 (x64, OS x64)',
     'Sources:',
     '- WinGet: found (standard)',
     '- npm: found (standard)',
     '- Skills: found (standard)',
     '- uv: found (standard)',
     '- pip: found (standard)',
     '- Chocolatey: not_found [NotInstalled]',
     '- .NET: found (standard)',
     '- GitHub CLI: not_found [NoExtensions]',
     '- Scoop: not_found [NotInstalled]',
     '- PowerShell: not_found [NoUserModules]',
     '- PowerShell 7: not_found [NotInstalled]',
     '- VS Code: found (standard)',
     '- VS Code Insiders: not_found [NotInstalled]',
     '- Cursor: not_found [NotInstalled]',
     '- VSCodium: not_found [NotInstalled]',
     '- Cargo: found (cargo-home)',
     '- pnpm: found (pnpm-home)',
     '- pipx: found (standard)',
     '- Bun: not_found [NotInstalled]',
     '- Composer: not_found [NotInstalled]'
   ].join('\n')
   if(p.preview)return text
   await navigator.clipboard.writeText(text)
   return true
 }
 case 'watch.enable':case 'watch.remove':case 'rules.edit':case 'rules.drop':case 'rules.reset':case 'rules.recover':
   simulated();return settings
 case 'share':await navigator.clipboard.writeText(p.text??'');return true
 case 'share.png':simulated();return false
 case 'share.preview':return p
 case 'ai.transfer':simulated(prefs.dict['Demo only. No file was saved.']);throw -32800
 case 'ai.planStore':{
  const isOllama=p.store!=='hf'
  return {
   platform:isOllama?'Ollama':'HuggingFace',
   sourceRoot:isOllama?'C:\\Models\\Ollama':'C:\\Models\\Hugging Face',
   targetPath:isOllama?'D:\\AI-Store\\ollama-models':'D:\\AI-Store\\huggingface-cache',
   envVar:isOllama?'OLLAMA_MODELS':'HF_HOME',
   envCommand:isOllama?'setx OLLAMA_MODELS "D:\\AI-Store\\ollama-models"':'setx HF_HOME "D:\\AI-Store\\huggingface-cache"',
   files:isOllama?24:48,totalBytes:isOllama?28*GB:16*GB,freeBytes:420*GB,enoughSpace:true,junctionSupported:true,busy:false
  }
 }
 case 'ai.relocate':simulated(prefs.dict['Demo only. No file was saved.']);return {id:'reloc-demo',junction:true,files:4,bytes:7*GB}
 case 'ai.rollback':{
  if(p.id)removed.add(p.id)
  return {status:'ok'}
 }
 case 'ai.scan':case 'ai.folders.add':case 'ai.folders.remove':return radar()
 case 'ai.prepare':
   aiDirect=!!p.direct;plan=p.ids??[];return {planId:method,direct:aiDirect}
 case 'cleanup.prepare':
   cleanupDirect=!!p.direct;plan=p.ids??[];return {planId:method}
 case 'dev.prepare':
   devDryRun=!!p.dryRun;plan=p.ids??[];return {planId:method}
 case 'dev.inspect.prepare':case 'sweeper.prepare':
   plan=p.ids??[];return {planId:method}
 case 'ai.execute':{
   const selected=new Set(plan)
   const direct=aiDirect
   aiDirect=false
   plan=[]
   if(!selected.size||direct!==(p.confirmed===true))throw -32602
   const mock=(globalThis as any).__aiMock
   if(mock?.failOnce){
    mock.failOnce=false
    return {declined:false,direct,errorCode:'fileBusy',errorPath:'C:\\Models\\Orbit.gguf'}
   }
   const active=orbitIds.filter(id=>!removed.has(id))
   const remaining=active.filter(id=>!selected.has(id))
   const preservedSharedBlobs=remaining.length>0&&remaining.length<active.length?1:0
   const layerOwner=remaining.length?undefined:active[0]
   const picked=models.filter(x=>available(x)&&!x.blocked&&selected.has(x.id))
     .map(x=>({...x,bytes:x.exclusiveBytes+(x.id===layerOwner?20*GB:0)}))
   if(picked.length!==selected.size)throw -32602
   if(direct){
     for(const item of picked)removed.add(item.id)
     const r={declined:false,direct:true,bytes:sum(picked),quarantined:picked.length,preservedSharedBlobs,skipped:0,seconds:.2}
     recordAudit('ai',r.quarantined,r.bytes,false,'AI Radar')
     return r
   }
   const r={...move(picked,[...selected],'Duplicate'),direct:false,preservedSharedBlobs}
   const undoKey='u-ai-'+(auditSequence+1)
   modelUndo.set(undoKey,picked.map(x=>x.id))
   undoEntries.unshift({id:undoKey,undoKey,kind:'vault',name:picked.length===1?picked[0].name:'AI Radar · '+picked.length,utc:ago(0)})
   recordAudit('ai',r.quarantined,r.bytes,true,'AI Radar',undoKey)
   return r
 }
 case 'vault.count':return Array.from(vault.values()).reduce((n,x)=>n+x.count,0)
 case 'vault.inspect':return (p.ids??[]).map(id=>({id,status:id==='sample-45'?'occupied':'verified'}))
 case 'vault':case 'vault.page':{
  if(method==='vault')vaultRows=Array.from(vault.values())
  const offset=p.offset??0
  return {entries:vaultRows.slice(offset,offset+1024),total:vaultRows.length,scanId:'demo',unresolved:false}
 }
 case 'games':case 'games.add':case 'games.remove':
   return {...library,findings:library.findings.filter(available)}
 case 'games.move':{
   const items=library.findings.filter(item=>item.eligible).map(item=>({...item,name:item.path.split('\\').at(-1)!}))
   return move(items,p.id?[p.id]:[],'Downloads').quarantined===1
 }
 case 'hub.prepare':
   if(p.preview)return {order:(p.ids??[]).map((_,i)=>({manager:i?'WinGet':'pip',name:'Example '+(i+1)})),snapshots:['pip freeze','winget export'],commands:[],freeBytes:40*1024*MB}
   hubAction=p.action??'';plan=p.ids??[];return {planId:method}
 case 'hub.execute':{
   const action=hubAction,ids=plan
   hubAction='';plan=[]
   if((action==='review'||action==='unpin')&&reminders.delete(ids[0]))return true
   if(action==='rollback'){
     const target=undoEntries.find(x=>available(x)&&ids.includes(x.id))
     if(!target)return {status:'missing'}
     removed.add(target.id)
     if(target.id==='u-vault')vault.delete('sample-19')
     for(const id of modelUndo.get(target.id)??[]){
       if(vault.delete(id))removed.delete(id)
     }
     modelUndo.delete(target.id)
     return {status:'ok'}
   }
   if(action==='move'){
     const res=move(leftoverEntries,ids,'Leftover')
     return {done:res.quarantined}
   }
   if(action==='toggle'){
     const item=startupEntries.find(x=>!x.critical&&ids.includes(x.id))
     if(item)item.on=!item.on
     return 'ok'
   }
   if(action==='uninstall')return {rows:leftoverEntries.filter(available),scanFailed:false}
   if(action==='preview')return {appName:'Studio Editor',count:1,totalBytes:420*MB,entries:[{path:'AppData\\Local\\StudioEditor',bytes:420*MB,files:84}]}
   if(action==='footprint')return {bytes:2420*MB,installBytes:2*GB,appDataBytes:420*MB,files:1842,truncated:false}
   if(action==='copy'){
     const row=[...wingetBase.map(x=>({...x,manager:'WinGet'})),...extraPackages].find(x=>x.id===ids[0])
     if(!row)throw new Error()
     const {name,available}=row
     const examples:Record<string,string>={
       WinGet:'winget upgrade --id '+row.idText+' --exact --source '+row.source,
       npm:'npm install --global '+name+'@'+available+' --no-audit --no-fund',
       pnpm:'pnpm add --global '+name+'@'+available,
       Bun:'bun update --global '+name,
       Composer:'composer global require '+name+':'+available+' --no-interaction --no-ansi',
       pip:'python -m pip install --user --upgrade --only-binary=:all: '+name+'=='+available,
       pipx:'pipx upgrade '+name,uv:'uv tool upgrade '+name,
       Skills:'skills update '+name+' -g -y --json',Cargo:'cargo install-update '+name,
       '.NET':'dotnet tool update --global '+name,
       'VS Code':'code --install-extension '+name,
       'VS Code Insiders':'code-insiders --install-extension '+name,
       Cursor:'cursor --install-extension '+name,
       VSCodium:'codium --install-extension '+name,
       'PowerShell 7':'pwsh -NoProfile -Command "Update-Module -Name '+name+' -Scope CurrentUser -Confirm:$false"'
     }
     await navigator.clipboard.writeText('# Demo: '+examples[row.manager])
     return {copied:true}
   }
   if(action==='skip'||action==='pin'){
     const row=[...wingetBase.map(x=>({...x,manager:'WinGet'})),...extraPackages].find(x=>x.id===ids[0])
     if(!row)throw new Error()
     if(action==='skip'){
       localIgnores.set(row.key,{version:row.available,name:row.name,manager:row.manager,id:row.idText})
       return {skipped:row.available}
     }
     if(row.manager!=='WinGet'){
       localIgnores.set(row.key,{version:'',name:row.name,manager:row.manager,id:row.idText})
       return {pinned:true}
     }
     return simulated()
   }
   if(action==='unpin'){
     const row=[...wingetBase.map(x=>({...x,manager:'WinGet'})),...extraPackages].find(x=>x.id===ids[0])
     const key=row?.key??ids[0].replace(/^local-pin:/,'')
     if(localIgnores.delete(key))return {unpinned:true}
     return simulated()
   }
   if(action==='import'){
     return {entries:[
       {manager:'WinGet',source:'winget',id:'Northwind.StudioEditor',name:'Studio Editor',installed:'4.2.1',available:'4.3.0',command:'# Demo: winget install --id Northwind.StudioEditor --exact --source winget'},
       {manager:'Cargo',source:'Cargo',id:'ripgrep',name:'ripgrep',installed:'14.0.0',available:'14.1.0',command:'# Demo: cargo install ripgrep'}
     ]}
   }
   if(action==='update'){
    const tokens=ids.map((id,index)=>String(id).replace(/-dry$/,''))
    const system=systemBase.find(x=>x.id===tokens[0])
    if(system){
     return (async()=>{
      const hook=(globalThis as any).__wingetMock??{}
      const fail=new Set<string>(Array.isArray(hook.fail)?hook.fail:[])
      emit('package',{step:1,total:1,name:system.name,key:system.key})
      await new Promise(resolve=>setTimeout(resolve,hook.delay??350))
      if(fail.has(system.key)||fail.has(system.id))return {historySaved:true,done:0,results:[{id:system.id,key:system.key,name:system.name,state:'Failed',code:hook.code??5,reason:hook.reason??'adminRequired',retryable:true,detail:hook.detail??null,success:false}]}
      systemUpdated.add(system.id)
      recordAudit('system-update',1,system.sizeBytes,false,system.kind)
      const reboot=!!system.rebootRequired
      return {historySaved:true,done:1,results:[{id:system.id,key:system.key,name:system.name,state:reboot?'RebootRequired':system.kind==='windows'||system.kind==='driver'?'Updated':'Completed',reason:reboot?'rebootRequired':'ok',success:true}]}
     })()
    }
    return (async()=>{
     const results:{id:string,key:string,name:string,fromVersion?:string,toVersion?:string,state:string,code?:number,reason?:string,retryable?:boolean,detail?:string|null,success:boolean}[]=[]
     const hook=(globalThis as any).__wingetMock??{}
     const fail=new Set<string>(Array.isArray(hook.fail)?hook.fail:[])
     let done=0
     for(let i=0;i<ids.length;i++){
      if(demoPaused)await new Promise<void>(resolve=>pauseWaiters.push(resolve))
      const undo=tokens[i].startsWith('undo:')
      const row=[...wingetBase,...extraPackages].find(x=>x.id===(undo?tokens[i].slice(5):tokens[i]))
      const key=row?.key??tokens[i],name=row?.name??key
      const delay=hook.delay??350
      emit('package',{step:i+1,total:ids.length,name,key,stage:'downloading',percent:45,detail:'Downloading installer…'})
      const started=generation
      await new Promise(resolve=>setTimeout(resolve,Math.max(40,Math.floor(delay/2))))
      if(started!==generation)break
      emit('package',{step:i+1,total:ids.length,name,key,stage:'installing',percent:null,detail:'Installing update…'})
      await new Promise(resolve=>setTimeout(resolve,Math.max(40,delay-Math.floor(delay/2))))
      if(started!==generation)break
      if(fail.has(key)){
       results.push({id:key,key,name,fromVersion:row?.installed,toVersion:row?.available,state:'Failed',code:hook.code??1603,reason:hook.reason??'failed',retryable:true,detail:hook.detail??null,success:false})
      }else{
       done++
       if(undo&&row){
        wingetUpdated.delete(row.id)
        const index=recentUpdates.findIndex(entry=>entry.id===tokens[i])
        if(index>=0)recentUpdates.splice(index,1)
       }else if(row){
        if(row.available&&!hook.unchanged?.includes(key))wingetUpdated.add(row.id)
        recentUpdates.unshift({...row,id:'undo:'+row.id,info:row.source+' · '+row.installed+(row.available?' → '+row.available:''),
          installed:row.available,available:row.installed,reversible:['pip','npm'].includes(row.source),on:true})
       }
       results.push({id:key,key,name,fromVersion:row?.installed,toVersion:row?.available,state:row?.available?'Updated':'Completed',reason:'ok',success:true})
      }
     }
     demoPaused=false
     return {historySaved:true,done,results}
    })()
   }
   return simulated()
 }
 case 'hub.cache':return {cached:false}
 case 'hub.github.list':return [...tracked.values()]
 case 'hub.github.add':
  if(p.repo)tracked.set(p.repo.toLowerCase(),{repo:p.repo,installedTag:p.installedTag})
  return [...tracked.values()]
 case 'hub.github.remove':
  if(p.repo)tracked.delete(p.repo.toLowerCase())
  return [...tracked.values()]
 case 'hub.refreshIndexes':simulated(prefs.dict['Demo only. No file was saved.']);return {ok:false}
 case 'hub.pipCheck':return {ok:true,warning:null}
 case 'hub.github.download':simulated(prefs.dict['Demo only. No file was saved.']);return {ok:true,sha256Verified:true,revealId:'demo-dl'}
 case 'hub.platform':return {tpm:'Enabled',bitLocker:'Enabled',driversStatus:'Available',drivers:[{kind:'DISPLAY',publisher:'Demo Graphics',date:'2026-09-10'}],eventsStatus:'Available',events:{shutdowns:1,bugchecks:0,critical:1}}
 case 'hub.pathAudit':return {totalEntries:14,duplicateCount:1,missingCount:1,shadowedCount:1,entries:[{index:1,scope:'system',path:'C:\\Windows\\System32',exists:true,duplicate:false,windowsAppsTrap:false}],shadows:[{binary:'python.exe',winner:'C:\\Users\\Demo\\AppData\\Local\\Microsoft\\WindowsApps\\python.exe',shadowed:['C:\\Python312\\python.exe'],windowsAppsTrap:true}]}
 case 'hub.healthSnapshots':return [{schemaVersion:1,id:'snap-demo-1',capturedAtUtc:'2026-12-24T10:00:00Z',label:'Last week',freeBytes:92*GB,totalBytes:512*GB,pendingReboot:false,defenderStatus:'Healthy',secureBoot:'Enabled',powerPlan:'Balanced'}]
 case 'hub.healthSnapshotSave':return [{schemaVersion:1,id:'snap-demo-2',capturedAtUtc:'2026-12-31T10:00:00Z',label:'Now',freeBytes:96*GB,totalBytes:512*GB,pendingReboot:false,defenderStatus:'Healthy',secureBoot:'Enabled',powerPlan:'Balanced'},{schemaVersion:1,id:'snap-demo-1',capturedAtUtc:'2026-12-24T10:00:00Z',label:'Last week',freeBytes:92*GB,totalBytes:512*GB,pendingReboot:false,defenderStatus:'Healthy',secureBoot:'Enabled',powerPlan:'Balanced'}]
 case 'hub.healthSnapshotDiff':return {beforeId:'snap-demo-1',afterId:'snap-demo-2',freeBytesDelta:4*GB,flagChanges:[]}
 case 'hub.deadAssociations':return [{id:'demo-association',kind:'url-protocol',name:'oldapp-proto',subKey:'Software\\Classes\\oldapp-proto\\shell\\open\\command',targetPath:'C:\\Tools\\OldApp\\oldapp.exe',eligible:true,command:'"C:\\Tools\\OldApp\\oldapp.exe" "%1"'}]
 case 'hub.deadAssociations.remove':return {removed:1,skipped:0}
 case 'hub.packageConfig':return [
  {manager:'WinGet',detected:true,sources:[],cacheBytes:0,secretsRedacted:true,settings:['source.autoUpdateIntervalInMinutes = 15'],sourcesAvailable:false,installMode:'packaged'},
  {manager:'Chocolatey',detected:true,sources:['chocolatey'],cacheBytes:8*MB,secretsRedacted:true,settings:[],sourcesAvailable:true},
  {manager:'Scoop',detected:true,sources:['main','extras'],cacheBytes:12*MB,secretsRedacted:false,settings:[],sourcesAvailable:true}]
 case 'hub.savings':return {totalBytes:28*GB,last30DaysBytes:6*GB,totalActions:14,last30DaysActions:3}
 case 'hub.networkDiag':return {hosts:{exists:true,sizeBytes:1024,activeEntries:2,duplicateHosts:0,commentLines:18,anomalyCount:0,truncated:false,hostsIcsExists:false},proxy:{envProxySet:false,envProxyVars:[],winInetEnabled:false,winInetAutoConfig:false,winInetAutoConfigScheme:'',credentialsDetected:false},dnsGuidance:'Read-only status. Inspect or flush DNS only manually via ipconfig /displaydns or ipconfig /flushdns.'}
 case 'trust.bundleDiff':return {schemaVersion:1,summaryChanged:true,changes:[{section:'settings-redacted.json',key:'theme',before:'Dark',after:'Light'}],sourceChanges:[{section:'sources.json',key:'WinGet',before:'Found',after:'TimedOut'}],auditCountDelta:2}
 case 'trust.auditScript':return true
 case 'trust.auditPrune':{
   const cutoff=Date.now()-(p.days??90)*86400000
   const removal=auditEntries.filter(row=>!row.reversible&&!row.undoKey&&!row.undoKeys?.length&&
     ['update-check','system-update','uninstall','purge','close','migration'].includes(row.kind)&&
     ['ok','completed','failed','cancelled'].includes(row.status)&&Date.parse(row.utc)<cutoff)
   const links=new Set(auditEntries.flatMap(row=>[row.undoKey,...(row.undoKeys??[])].filter(Boolean)))
   const key='Remove {0} completed entries · keep {1} protected undo links'
   if(!window.confirm((prefs.dict[key]??key).replace('{0}',String(removal.length)).replace('{1}',String(links.size))))throw -32800
   for(const row of removal)auditEntries.splice(auditEntries.indexOf(row),1)
   return removal.length
 }
 case 'trust.references':return [{kind:'github',index:0,state:'corrupt',token:'sample',removable:true},{kind:'venv',index:1,state:'duplicate',token:'sample',removable:false}]
 case 'trust.referenceRemove':return false
 case 'trust.selfCheck':return [
  {key:'settings',state:'valid',bytes:4096,count:14,resettable:false},
  {key:'registry',state:'valid',bytes:1200,count:3,resettable:false},
  {key:'tasks',state:'legacy-unhashed',bytes:1024,count:1,resettable:false},
  {key:'relocations',state:'missing',bytes:800,count:1,resettable:false},
  {key:'audit',state:'valid',bytes:2048,count:auditEntries.length,resettable:false},
  {key:'health',state:'valid',bytes:8120,count:3,resettable:false},
  {key:'disk',state:'valid',bytes:81600,count:6,resettable:false},
  {key:'vault',state:'valid',bytes:410*MB,count:12,resettable:false},
  {key:'duplicates',state:selfCache?'corrupt':'missing',bytes:selfCache?4096:0,count:0,resettable:selfCache}].map(row=>({...row,skipped:0}))
 case 'trust.resetCaches':{const cleared=Number(selfCache);selfCache=false;return cleared}
 case 'dev.venvScan':return {items:[
  {id:'demo-linked',kind:'venv',name:'demo-ml\\.venv',path:'C:\\Projects\\demo-ml\\.venv',pythonVersion:'3.12.7',sizeBytes:420*MB,fileCount:1840,linkedProject:true,blocked:'linked-project',longPath:false},
  {id:'demo-orphan',kind:'venv',name:'demo-archived\\.venv',path:'C:\\Projects\\demo-archived\\.venv',pythonVersion:'3.11.9',sizeBytes:170*MB,fileCount:852,linkedProject:false,blocked:'',longPath:true}],totalBytes:590*MB,skipped:0}
 case 'dev.venvMove':return [{id:'demo-orphan',moved:false,reason:'partial-failure',bytes:8*MB,files:12,groupId:'demo-venv-group'}]
 case 'dev.venvRestore':return true
 case 'settings.backup.export':simulated(prefs.dict['Demo only. No file was saved.']);return {saved:true,privacy:!!p.privacy}
 case 'settings.backup.preview':return {token:'11111111-2222-3333-4444-555555555555',privacyExport:true,diff:[{field:'theme',before:'Dark',after:'Light'},{field:'quarantineTtlDays',before:'30',after:'14'}]}
 case 'settings.backup.apply':simulated();return prefs
 case 'hub.managed':simulated();return {before:'1.0',after:'1.1'}
 case 'hub.reveal':simulated();return true
 case 'hub.list':{
   if(p.tab==='undo')return undoEntries.filter(x=>available(x)&&(!modelUndo.has(x.id)||modelUndo.get(x.id)!.some(id=>vault.has(id))))
   if(p.tab==='storage')return {
     ...system,worker:'',rows:[],
     health:{secureBoot:'Enabled',powerPlan:'Balanced',
       powerBattery:{batteryStatus:'No battery',wearPercent:null,designCapacityMwh:null,fullChargeCapacityMwh:null,cycleCount:null,hiberfilBytes:6*GB,pagefileBytes:4*GB,fastStartup:true,guidance:'Read-only status. Adjust hibernation or pagefile only manually via powercfg /h or System Properties.'},
       elevated:false,
       reboot:{cbsPending:false,windowsUpdatePending:false,pendingFileRenames:0,anyPending:false},
       defender:{status:'Healthy',signatureVersion:'1.423.180.0',ageDays:0,realTimeEnabled:true},
       drives:[{device:'C:',mediaType:'SSD / NVMe',status:'Requires administrator',wearPercent:null,tempC:null,note:'SMART wear/temperature requires administrator rights.'}],
       stores:[
         {name:'SoftwareDistribution',status:'Measured',bytes:640*MB,guidance:'Managed by Windows Update service.'},
         {name:'Delivery Optimization',status:'Measured',bytes:410*MB,guidance:'Cleared via Settings → Delivery Optimization or Disk Cleanup.'},
         {name:'WinSxS',status:'Requires administrator',bytes:null,guidance:'Manual check only: Dism /Online /Cleanup-Image /AnalyzeComponentStore (never run automatically).'},
         {name:'System Restore',status:'Requires administrator',bytes:null,guidance:'Managed via Windows System Protection (vssadmin list shadowstorage).'}
       ]
     },
     browsers:[
       {browser:'Edge',profile:'Default',running:true,bytes:310*MB,files:4120,caches:['Cache','Code Cache','GPUCache','DawnCache'],protectedData:['Cookies','Passwords','History','Bookmarks','Extensions']},
       {browser:'Firefox',profile:'default-release',running:false,bytes:185*MB,files:2190,caches:['cache2'],protectedData:['Cookies','Passwords','History','Extensions']}
     ]
   }
   if(p.tab==='apps')return {worker:'',rows:[
     {id:'a0',name:'Studio Editor',scope:'HKLM 64',info:'Northwind Labs · 4.2.1 · HKLM 64',date:'2026-03-14',sort:'20260314',bytes:2*GB},
     {id:'a1',name:'Orbit Launcher',scope:'HKCU',info:'Orbit Interactive · 2.8.0 · HKCU',date:'2026-02-28',sort:'20260228',bytes:GB},
     {id:'a2',name:'Vector Tools',scope:'HKLM 32',info:'Atelier Software · 1.9.4 · HKLM 32',date:'2026-01-19',sort:'20260119',bytes:680*MB}
   ]}
   if(p.tab==='center'){
    const start=generation
    const batches=[]
    const hook=(globalThis as any).__centerMock??{}
    const failSet=new Set<string>(Array.isArray(hook.fail)?hook.fail:[])
    const allNames=['WinGet',...new Set(extraPackages.map(x=>x.manager)),...systemSources]
    const names=Array.isArray(p.sources)&&p.sources.length?allNames.filter(n=>p.sources!.includes(n)):allNames
    emit('source.plan',{sources:names,total:names.length})
    for(const name of names){
     const started=performance.now();await new Promise(resolve=>setTimeout(resolve,hook.delay??65))
     if(start!==generation)throw -32800
     const failed=failSet.has(name)
     const rows=failed?[]:(systemSources.includes(name)
      ?systemBase.filter(x=>x.manager===name&&!systemUpdated.has(x.id))
      :(name==='WinGet'?wingetBase.map(x=>({...x,manager:name})):extraPackages.filter(x=>x.manager===name)).filter(x=>!wingetUpdated.has(x.id)).map(decorateDemoRow))
     const batch=failed?{manager:name,state:'TimedOut',rows:[]}:
       hook.cached&&['Windows Update','Drivers'].includes(name)?{manager:name,state:'Partial',reason:'Cached Windows Update results',rows}:{manager:name,rows}
     Object.assign(batch,{tier:systemSources.includes(name)?'system':name==='WinGet'?'app':['uv','pipx','.NET','Cargo'].includes(name)?'cli':'ecosystem',elapsedMs:Math.round(performance.now()-started),environments:name==='pip'?['Python 3.12','Python 3.13']:[]})
     emit('updates.batch',batch)
     batches.push(batch)
    }
    return {worker:'bundle',checkedAt:new Date().toISOString(),batches,missing:demoMissingSources,rebootRequired:systemBase.some(x=>x.kind==='windows'&&!systemUpdated.has(x.id))}
   }
   if(p.tab==='winget'){
    const hook=(globalThis as any).__wingetMock??{}
    if(hook.state==='missing'||hook.state==='error')
     return {worker:'winget',state:hook.state,detail:hook.detail,partial:false,rows:[]}
    const rows=wingetBase.filter(x=>!wingetUpdated.has(x.id)).map(decorateDemoRow)
    return {worker:'winget',checkedAt:new Date().toISOString(),state:rows.length?'updates':'current',partial:false,rows}
   }
   if(p.tab==='pins')return {worker:'winget',rows:[
     ...Array.from(reminders).map((id,i)=>({id,name:'Example '+id,info:'Scoop · '+id,manager:'Scoop',local:true,reviewDue:true,reviewOn:'2026-03-01',ignoredVersion:i?'3.2':null})),
     {id:'p0',name:'Orbit Launcher',info:'Orbit.Launcher · 2.8.*',manager:'WinGet',local:false},
     ...Array.from(localIgnores.entries()).map(([key,r])=>({id:'local-pin:'+key,name:r.name,info:r.manager+' · '+r.id+(r.version?' · '+r.version:''),manager:r.manager,local:true}))
   ]}
   if(p.tab==='history')return {worker:'winget',rows:[...recentUpdates,
     {id:'h0',name:'Studio Editor',info:'4.1.0 → 4.2.1',date:'2026-03-14',on:true,key:'Northwind.StudioEditor'}
   ]}
   if(p.tab==='startup')return {worker:'',rows:startupEntries.map(x=>({...x}))}
   if(p.tab==='left')return {worker:'',rows:leftoverEntries.filter(available)}
   if(p.tab==='appx')return {worker:'',rows:[
     {id:'x0',name:'Clipchamp',info:'Clipchamp.Clipchamp',risk:'safe'},
     {id:'x2',name:'Studio Notes',info:'Example.StudioNotes',risk:'caution'},
     {id:'x1',name:'Windows Security',info:'Microsoft.SecHealthUI',risk:'protected'}
   ]}
   return {...system,worker:'',rows:[]}
 }
 case 'folders.preview':return {downloads:{files:29,folders:3,bytes:2*GB},documents:{files:9,folders:4,bytes:GB},pictures:{files:107,folders:2,bytes:3*GB}}
 case 'settings':return settings
 case 'settings.save':Object.assign(settings,p);return prefs
 case 'preset.import':simulated();return prefs
 case 'cleanup.scan':return {preview:false,scanId:'cleanup',profile:p.profile,rows:caches.filter(available).map(x=>({...x,profile:p.profile}))}
 case 'cleanup.execute':{
   const picked=caches.filter(x=>available(x)&&plan.includes(x.id)&&(cleanupDirect?x.direct:x.id!=='bin'))
   if(cleanupDirect)for(const x of picked)removed.add(x.id)
   else move(picked,plan,'Cleanup')
   plan=[]
   const bytes=sum(picked)
   recordAudit('cleanup',picked.length,bytes,!cleanupDirect,'Cleanup')
   return {bytes,seconds:.4,failed:0,skipped:0,delta:cleanupDirect?bytes:0,quarantined:!cleanupDirect,
     groups:picked.map(({group,bytes})=>({group,bytes})),outcome:'Completed'}
 }
 case 'sweeper.plan':{
  const rows=['cleanup','dup','sweeper','dev','ai','disk'].map((route,i)=>({route,bytes:[2,1,3,7,9,5][i]*GB,count:[124,2,4,50,1,6][i],overlap:i===5?2:0,unknown:i===4?3:0}))
  return {rows,total:sum(rows)}
 }
 case 'sweeper.scan':return {scanId:'downloads',folder:'C:\\Downloads',totalBytes:sum(downloads.filter(available)),skipped:0,errors:0,rows:downloads.filter(available)}
 case 'sweeper.execute':{
   const r=move(downloads,plan,'Downloads')
   recordAudit('sweeper',r.quarantined,r.bytes,true,'Downloads')
   return r
 }
 case 'dev.git':return {status:'dirty-local',safe:false,commit:'2026-03-01T10:00:00Z'}
 case 'dev.scan':return {errors:0,skipped:0,page:page(projects.filter(available)),scanId:'dev',containers:{disks:[]}}
 case 'dev.execute':{
   if(devDryRun){
    const picked=projects.filter(x=>plan.includes(x.id)&&available(x))
    devDryRun=false;plan=[]
    return {bytes:sum(picked),skipped:0,dryRun:true,seconds:.2}
   }
   devDryRun=false
   return move(projects,plan,'Build')
 }
 case 'dev.inspect.execute':return move(devCaches.filter(x=>!x.readOnly),plan,'Build')
 case 'dev.inspect':{
   const caches=devCaches.filter(available)
   const included=caches.filter(item=>item.reasonCode!=='ai-radar-ref')
   const roots=included.filter(item=>!included.some(parent=>item.path.toLowerCase().startsWith(parent.path.toLowerCase()+'\\')))
   return {scanId:'dev',dockerSummary:null,dockerRows:prefs.privacy?[]:[
     {type:'Images',total:'8',active:'2',size:'6.4GB',reclaimable:'4.2GB (65%)',reclaimableBytes:4.2*GB},
     {type:'Containers',total:'3',active:'1',size:'180MB',reclaimable:'120MB (66%)',reclaimableBytes:120*MB},
     {type:'Local Volumes',total:'4',active:'1',size:'1.2GB',reclaimable:'450MB (37%)',reclaimableBytes:450*MB},
     {type:'Build Cache',total:'34',active:'0',size:'3.8GB',reclaimable:'3.8GB',reclaimableBytes:3.8*GB}
   ],totalVhdxBytes:sum(virtual),totalCacheBytes:sum(roots),
    skipped:0,errors:0,rows:[...virtual,...caches]}
 }
 case 'duplicates.pick':case 'duplicates.fromDisk':case 'downloads':case 'documents':case 'pictures':return copies.every(available)?[{hash:'9c841b30',rows:copies}]:[]
 case 'unlock.pick':case 'unlock.refresh':return {id:'sample',name:'Replay.mp4',rows:[]}
 case 'updates.copy':{
   const cmd=lastUpdate?.command??''
   if(!cmd)throw -32000
   await navigator.clipboard?.writeText(cmd).catch(()=>{})
   return true
 }
 case 'updates.auto':return autoUpdates=!autoUpdates
 case 'updates.check':{
   const hook=(globalThis as any).__updateMock??{}
   if(hook.checkError)throw hook.checkError
   return lastUpdate=demoCheck()
 }
 case 'updates.install':{
   const hook=(globalThis as any).__updateMock??{}
   return (async()=>{
    const wait=()=>new Promise(resolve=>setTimeout(resolve,hook.delay??25))
    emit('updates.stage',{stage:'download'})
    await wait()
    emit('updates.progress',Math.floor((hook.bytes??100)/2))
    await wait()
    emit('updates.progress',hook.bytes??100)
    emit('updates.stage',{stage:'verify'})
    await wait()
    emit('updates.stage',{stage:'verify',hash:'a'.repeat(64)})
    await wait()
    if(hook.failCode){throw hook.failCode}
    emit('updates.stage',{stage:'prepare'})
    await wait()
    emit('updates.stage',{stage:'restart'})
    await wait()
    return true
   })()
 }
 case 'trust.status':return {runtime:null,auto:autoUpdates,update:lastUpdate,version:prefs.version,repoSlug:'youuma1/cleanup-studio',audit:auditEntries.map(e=>({...e,undoKey:'undoKey' in e?e.undoKey:null,section:['cleanup','ai','quarantine','startup','rules','updates','registry'].includes(e.kind)?e.kind:'other',detail:prefs.privacy?'••••':e.detail})),auditCapacity:{count:auditEntries.length,limit:500,bytes:auditEntries.length*320,maxBytes:524288,percent:Math.min(100,Math.floor(auditEntries.length*100/500)),warning:auditEntries.length>=400&&auditEntries.length<500,paused:auditEntries.length>=500}}
 default:return simulated()
 }
}
export async function call<T>(method:string,params:object={},files?:File[]):Promise<T>{
 return await dispatch(method,params) as T
}
